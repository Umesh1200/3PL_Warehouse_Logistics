# MDM-5.1 — Final Acceptance Correction Report (C01–C03)

- **Repository:** `Umesh1200/3PL_Warehouse_Logistics`
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Correction Starting Baseline:** `9d18163355a700aa0fb2edaa49a988f96799c955`
- **CI-Verified Implementation SHA (C01–C03 + C01-R01/C02-R01 + T01–T03 + T01-R01/T02-R01):** `8b72eeb27d4cc18b24f4fed64028cfdb646e41a9`
- **Verified CI Run:** [Run `48262093693`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48262093693) — **Success (3/3 required jobs passed)**
- **Additive Migration:** `20261209052513_MDM5_1_C01_VaultCleanupObligations`
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`
- **Preserved User-Owned Untracked Artifacts:** `docs/Phase6_7_8_Discovery.md`, `mapnav/`

---

## 1. Root Causes & Exact Corrections (C01–C03)

| Finding | Root Cause | Exact Correction Implemented |
|---|---|---|
| **MDM51-C01** — Credential transaction outcome & durable compensation | `StoreCredentialAsync`/`RotateCredentialAsync` blindly revoked `stagedOpaqueRef` inside `catch` (risking destruction of a committed active secret if the DB commit succeeded but the acknowledgement was lost), executed post-commit revocations immediately even when nested inside a caller-owned uncommitted outer transaction, lacked durable retryable cleanup obligations across restarts, and built vault paths from mutable `ConnectionCode`. | Added stable `OperationId` (`Guid`) on `VaultedCredential` and new `VaultSecretCleanupObligation` entity/table (`vault_secret_cleanup_obligations`, unique on `(opaque_secret_reference, operation_id)`). Switched vault logical paths to collision-resistant immutable `conn/{conn.Id:N}/{normName}/v{nextVer}/{operationId:N}`. On staging exception, `ReconcileFailedStagingAsync` runs an **independent authoritative DB read** (`IServiceScopeFactory` fresh `ApplicationDbContext`) and **never destroys** a reference committed as active/overlap; on true rollback, persists a durable `VaultSecretCleanupObligation` in an independent transaction. Checked `_db.HasActiveTransaction` before executing immediate cleanup so caller-owned outer transactions persist cleanup obligations transactionally and never destroy live secrets if rolled back. Added idempotent, auditable `ProcessPendingCleanupObligationsAsync` (also swept by `IntegrationOutboxWorker`) that skips committed active references (`SkippedCommittedReference`), retries transient vault failures (`FailedRetryable`), and records `CleanupCompleted`/`CleanupFailed`/`CleanupSkipped` audits. |
| **MDM51-C02** — Explicit execution scope & durable denial audit | `ResolveActiveSecretsForExecutionAsync` and `ProcessPendingBatchAsync` implicitly treated `executionScope == null` as trusted; `VerifySecretAsync` had no execution scope parameter; null vs non-null client/facility mismatches were only partially checked; `RecordDeniedReadAsync` wrote `SecretAccessAuditLog` on the ambient `_db` inside the lock/business transaction so PostgreSQL rolled back the denial audit when `ForbiddenException` was thrown. | Made `executionScope` **mandatory** (fail-closed `ForbiddenException` whenever `executionScope == null`) across `ResolveActiveSecretsForExecutionAsync`, `VerifySecretAsync`, and `ProcessPendingBatchAsync`. Updated every consumer (`IntegrationOutboxWorker`, `IntegrationOutboxController`, unit tests, and `Mdm51PostgresCheck`) to pass explicit `IntegrationExecutionScope`. Added `ValidateClientScope`/`ValidateFacilityScope` exact nullable comparisons catching null vs non-null mismatches in both directions. Added pre-claim DB revalidation of Staff permissions and active `ClientFacilityAccess` in `ProcessPendingBatchAsync` for scoped sweeps. Refactored `RecordDeniedReadIndependentAsync` to commit `SecretAccessAction.AccessDenied` on an **independent DI scope / PostgreSQL transaction**, guaranteeing denied audit persistence even when the rejected business transaction rolls back, while preserving EF Core append-only immutability. |
| **MDM51-C03** — Authoritative outbox lease fencing | Phase 1 of `ProcessPendingBatchAsync` tracked claimed `IntegrationOutboxEvent` entities in `_db.ChangeTracker`; Phase 3 subsequently queried `_db.IntegrationOutboxEvents.Include(e => e.IntegrationConnection).FirstOrDefaultAsync(...)` on the same `_db`, allowing EF Core identity resolution to return the stale Phase 1 entity instead of the freshly locked PostgreSQL row modified by a recovering worker. | Cleared tracked entities (`ChangeTracker.Clear()`) after Phase 1 commits AND immediately inside Phase 3 **after** `ExecuteWithOutboxEventLockAsync` acquires the PostgreSQL `FOR UPDATE` row lock, guaranteeing fresh post-lock materialization of both `IntegrationOutboxEvent` and `IntegrationConnection`. Validated `HasValidLease(workerId, fencingToken, stepNow)` and connection eligibility against the freshly loaded state. Stale workers record `IntegrationOutboxAuditAction.StaleLeaseRejected` without overwriting the recovering worker's state and without aborting remaining items in the batch. |

---

## 2. Credential Recovery & Cleanup Guarantees (C01)

- **Ambiguous Commit Safety:** `IsReferenceCommittedAndActiveIndependentAsync` queries a fresh independent `DbContext` for `(OpaqueSecretReference == stagedRef || OperationId == operationId)` in `Active`/`RotatingOverlap` status before any staged cleanup. Committed active secrets are never revoked.
- **Outer Transaction Atomicity:** When `_db.HasActiveTransaction` is true (caller owns an outer transaction), `RotateCredentialAsync` and `RevokeCredentialAsync` persist `VaultSecretCleanupObligation` rows inside the caller's transaction and defer external vault destruction. Rolling back the outer transaction rolls back the obligations and preserves the live vault secret; committing the outer transaction commits the obligations durably for `ProcessPendingCleanupObligationsAsync`.
- **Restart & Fault Recovery:** Failed vault revocations transition `VaultSecretCleanupObligation` to `FailedRetryable` with exponential backoff and are automatically retried after process restart by `IntegrationOutboxWorker` / `ProcessPendingCleanupObligationsAsync`. Every cleanup pass re-checks committed active metadata before calling `RevokeSecretAsync`.

---

## 3. Execution-Scope Enforcement & Denied Audit Persistence (C02)

- **Fail-Closed Scope:** `executionScope == null` is unconditionally rejected with `ForbiddenException` in `ResolveActiveSecretsForExecutionAsync`, `VerifySecretAsync`, and `ProcessPendingBatchAsync`.
- **Exact Nullable Scope Validation:** Both `conn.ClientId == null` with `expectedClientId != null` and `conn.ClientId != null` with `ValidateClientScope = true, expectedClientId == null` (and equivalent `FacilityId` pairs) are rejected and audited.
- **Rollback-Resistant Denial Audit:** `RecordDeniedReadIndependentAsync` opens an independent `IServiceScope` + `ApplicationDbContext` to commit `SecretAccessAuditLog` (`Action = AccessDenied`, `Outcome = "Denied"`). Verified on PostgreSQL 16 (`Mdm51PostgresCheck` Step 14) that rolling back an explicit outer transaction after a `ForbiddenException` preserves the persisted `AccessDenied` audit row.

---

## 4. PostgreSQL Stale-Worker Concurrency Evidence (C03)

Verified deterministically on PostgreSQL 16 in `Mdm51PostgresCheck` Step 15 (and in unit tests `Mdm51C01C03CorrectionTests.C03_StaleWorkerFencing_RejectsLateCompletionPreservesWorkerBAndCompletesRestOfBatch`):
1. Worker A (`pg-c03-worker-A`, independent `DbContext` #1) claims `[evFence1, evFence2]` in Phase 1 and pauses inside `DispatchAsync(evFence1)` via a `TaskCompletionSource` barrier.
2. `evFence1`'s `lease_expires_at_utc` is deterministically expired in PostgreSQL.
3. Worker B (`pg-c03-worker-B`, independent `DbContext` #2) recovers `evFence1` with a new `LeaseFencingToken` and marks it `Succeeded`.
4. Worker A is released and resumes Phase 3 on its **original `DbContext` #1**:
   - Worker A's completion of `evFence1` is rejected (`StaleLeaseRejectedCount == 1`).
   - Worker A continues its batch and completes `evFence2` (`SucceededCount == 1`).
   - `integration_outbox_audit_logs` persists BOTH `StaleLeaseRejected` (`worker_id = 'pg-c03-worker-A'`) AND `Succeeded` (`worker_id = 'pg-c03-worker-B'`), with Worker B's final `Succeeded` state intact.

---

## 5. Local & CI Verification Evidence

| Verification Suite | Scope | Actual Result |
|---|---|---|
| **`.NET Unit & Security Regression Tests`** | `1,599` total tests (`+4` new C01–C03 tests in `Mdm51C01C03CorrectionTests`: ambiguous commit lost-ack, rollback cleanup + backend failure + restart recovery + committed-ref skip, missing scope + null/non-null mismatch + revoked Staff, deterministic stale-worker fencing & batch continuation) | **1,599 / 1,599 passed** (Local & CI Run [`48237438180`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48237438180) Job `148075912100`) |
| **`rollback-retry` (`PG-1`–`PG-131`)** | Additive migration `20261209052513_MDM5_1_C01_VaultCleanupObligations` + `Mdm51PostgresCheck` Steps 1–15 (including C01 outer-tx rollback/commit durable cleanup, C02 missing scope & rollback-resistant denial audit, C03 deterministic independent-DbContext stale-worker lease fencing) | **Passed** (CI Run [`48237438180`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48237438180) Job `148075912148`) |
| **`MDM-2.6 Live Backend Playwright E2E`** | All 11 mandatory live E2E scenarios including `mdm51-live-integrations.spec.ts` Tests 1–3 | **11 / 11 passed** (CI Run [`48237438180`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48237438180) Job `148075911819`) |
| **Frontend Build & Vitest** | `tsc --noEmit && vite build` + `npx vitest run --maxWorkers=1` (`18/18` files, unchanged frontend baseline) | **139 / 139 passed** |

---

## 6. Residual Closures: C01-R01 & C02-R01

### C01-R01 — Durable Pre-Write Staged-Secret Recovery
- **Mechanism (Zero New Migration):** Reused `OperationId`, `VaultSecretCleanupObligation`, and deterministic immutable vault path prediction (`ISecretVaultBackend.PredictOpaqueReference`: `hcv://{mount}/conn/{connId:N}/{name}/v{ver}/{opId:N}#v1` for HashiCorp Vault and `vault://local-dev/conn/{connId:N}/{name}/v{ver}/{opId:N}` for local dev). Before invoking `_backend.StoreSecretAsync`, `CredentialVaultService` persists a durable pre-write staging obligation on an **independent DB transaction** with `NextAttemptAtUtc = now + StagingReconciliationGraceSeconds` (default `120s`).
- **Safety Invariants:**
  - **In-flight protection:** Cleanup sweeps skip obligations inside the grace window and always verify `!(v.OpaqueSecretReference == ob.OpaqueSecretReference || v.OperationId == ob.OperationId)` in `Active`/`RotatingOverlap` status before calling `RevokeSecretAsync` (marking committed secrets `SkippedCommittedReference`).
  - **Outer transaction rollback after `StoreCredentialAsync` or `RotateCredentialAsync`:** The independent pre-write staging obligation survives the caller's outer rollback; once the grace window elapses, `ProcessPendingCleanupObligationsAsync` detects zero committed metadata for `OperationId`, destroys the orphaned staged secret, and preserves the previous primary credential untouched.
  - **Lost HTTP acknowledgement / process crash before commit:** Because the deterministic vault reference was persisted before the external write, recovery destroys the orphaned secret after restart/grace expiry without leaking versions.
- **Verified Regressions:**
  - Unit & vault fault-injection: `Mdm51C01C03CorrectionTests.C01R01_LostVaultHttpAck_PreservesInFlightGraceWindow_ThenCleansUpOrphanedSecretSafely` (`1,600 / 1,600` passed).
  - PostgreSQL 16 (`Mdm51PostgresCheck` Step 16): Verified outer-transaction rollback after both `StoreCredentialAsync` and `RotateCredentialAsync`, confirming orphaned staged secret destruction while preserving previous primary v1.

### C02-R01 — Per-Event Scoped Batch Execution Authorization
- **Mechanism:** In `IntegrationHubService.ProcessPendingBatchAsync`, when `!executionScope.IsTrustedSystemWorker`, `RevalidateScopedBatchAuthorizationAsync` runs both before Phase 1 (throwing `403 ForbiddenException` if already revoked) AND **immediately before dispatching each claimed event** in Phase 2 (re-verifying Staff user active status, `OutboxReplay`/`Manage` permissions, active `ClientFacilityAccess`, and exact `AllowedConnectionIds`/`ExpectedClientId`/`ExpectedFacilityId` scope).
- **Authorization Boundary (Already-Started vs Not-Yet-Started Dispatches):**
  - **Already-started dispatch (Event #1):** If revocation occurs while Event #1 is already executing external I/O, Event #1 completes Phase 3 fenced recording honestly so an already-executed external side effect is not lost or falsely retried.
  - **Not-yet-started dispatches (Event #2..N):** Per-event pre-dispatch revalidation catches the revocation, **blocks dispatch**, safely releases the lease under `ExecuteWithOutboxEventLockAsync` (verifying `HasValidLease` C03 fencing first!) via `ReleaseLeaseAfterAuthorizationRevoked` (`Status = FailedRetryable`, `AttemptCount` restored so retry budget is not burned, `ErrorCode = "CALLER_AUTHORIZATION_REVOKED"`), and aborts the remainder of the revoked Staff's batch. Independent `TrustedSystemWorker` background processing remains completely unaffected and immediately picks up the released event.
- **Verified Regression (PostgreSQL 16 — `Mdm51PostgresCheck` Step 17):**
  - Authorized Staff claims `[evAuth1, evAuth2]` and pauses inside `DispatchAsync(evAuth1)` via a `TaskCompletionSource`.
  - An independent `DbContext` revokes `ClientFacilityAccess`.
  - Resuming `evAuth1` completes `evAuth1` (`Succeeded`), **blocks dispatch of `evAuth2`** (`dispatchedByStaff` does NOT contain `evAuth2.Id`), releases `evAuth2` to `FailedRetryable` (`CALLER_AUTHORIZATION_REVOKED`), and verifies an independent `TrustedSystemWorker` sweep completes `evAuth2` cleanly.

### Final Verified CI Evidence (Run `48246060295` on `2be5a92d515c0d025d400f3d2e7ed3bff0aee755`)
- **`.NET Unit & Security Regression Tests`** (Job `148104708577`): **1,600 / 1,600 passed**
- **`rollback-retry`** (`PG-1`–`PG-131` Steps 1–17, Job `148104708628`): **Passed**
- **`MDM-2.6 Live Backend Playwright E2E`** (Job `148104708284`): **11 / 11 passed**

---

## 7. Terminal Acceptance Corrections: MDM51-T01, MDM51-T02 & MDM51-T03

### 7.1 Root Causes & Before/After Behavior

| Finding | Root Cause | Before | After |
|---|---|---|---|
| **MDM51-T01** — Exact-reference cleanup protection | `ProcessPendingCleanupObligationsAsync` checked `(OpaqueSecretReference == ob.OpaqueSecretReference \|\| OperationId == ob.OperationId)`. Because `RotateCredentialAsync` tags the new active replacement AND the old-secret cleanup obligations with the same `OperationId`, the new active replacement prevented destruction of the revoked/superseded predecessor. | Zero-overlap and successive-overlap old secrets were erroneously marked `SkippedCommittedReference` and leaked in the external vault. | Known revoked/superseded obligations (`VaultedCredentialId != null`) check **exact `OpaqueSecretReference` match ONLY** (never `OperationId`). Staged-secret reconciliation obligations (`VaultedCredentialId == null`) skip if exact `OpaqueSecretReference` is active/overlap OR if `OperationId` committed under a distinct actual returned reference (mismatched prediction). Historical `SkippedCommittedReference` obligations with `VaultedCredentialId != null` whose exact reference is inactive are safely requeued (`RequeueForExactReferenceVerification`) and destroyed idempotently. |
| **MDM51-T02** — Transaction-safe staged-secret reconciliation | `ProcessPendingCleanupObligationsAsync` did not acquire the integration-connection lock (`ExecuteWithIntegrationConnectionLockAsync`). If a caller-owned outer transaction stayed open beyond `NextAttemptAtUtc`, an independent cleanup worker could not see uncommitted metadata under MVCC and destroyed an in-flight secret before `COMMIT`. | Cleanup relied on the grace-window delay alone and raced with open caller-owned transactions and concurrent cleanup workers. | `ProcessPendingCleanupObligationsAsync` orders candidate obligations deterministically by `(IntegrationConnectionId, CreatedAtUtc)` and executes every obligation inside `ExecuteWithIntegrationConnectionLockAsync(connectionId)` with `ChangeTracker.Clear()` post-lock re-reads. An open staging transaction holds PostgreSQL `pg_advisory_xact_lock` + `integration_connections FOR UPDATE` until `COMMIT`, `ROLLBACK`, or crash, guaranteeing cleanup waits until the outcome is resolved and serializing concurrent cleanup workers without deadlocks. |
| **MDM51-T03** — Fail-closed scoped batch authorization | `ProcessPendingBatchAsync` only invoked `RevalidateScopedBatchAuthorizationAsync` when `_auth != null && _currentUser.IsAuthenticated && _currentUser.UserId.HasValue && Users.AnyAsync()`. Missing dependencies, unauthenticated callers, or empty `Users` bypassed authorization. | Non-trusted scoped batch execution could bypass DB-authoritative Staff authorization when prerequisites were absent. | Every non-trusted execution (`!executionScope.IsTrustedSystemWorker`) unconditionally requires non-null `_auth`, authenticated Staff `UserId`, and DB-authoritative `RevalidateScopedBatchAuthorizationAsync` both pre-claim and pre-dispatch (zero `Users.AnyAsync()` bypass). `TrustedSystemWorker` background processing and C03 completion fencing remain untouched. |

### 7.2 Credential Staging & Cleanup Synchronization Sequence (`T01` + `T02`)

```mermaid
sequenceDiagram
  participant Caller as Caller Outer Tx (Store / Rotate)
  participant PG as PostgreSQL 16 (Connection Lock)
  participant Cln as Independent Cleanup Worker
  participant Vault as External KMS / Local Vault

  Caller->>PG: Acquire pg_advisory_xact_lock(connId) + SELECT ... FOR UPDATE
  Caller->>PG: Independent Tx: Insert pre-write VaultSecretCleanupObligation (grace delay)
  Caller->>Vault: StoreSecretAsync(conn/{connId}/{name}/v{N}/{opId})
  Caller->>PG: Insert VaultedCredential (uncommitted in outer Tx)
  Note over Cln,PG: Cleanup eligibility reached while outer Tx is STILL OPEN
  Cln->>PG: Request ExecuteWithIntegrationConnectionLockAsync(connId)
  Note over Cln,PG: BLOCKS on PostgreSQL advisory + row lock until Caller COMMIT/ROLLBACK/crash
  alt Caller Commits Outer Tx
    Caller->>PG: COMMIT (releases lock; VaultedCredential now visible)
    Cln->>PG: Acquires lock -> Clear ChangeTracker -> Re-reads VaultedCredential
    Cln->>PG: Exact reference is Active -> MarkSkippedCommittedReference (secret preserved)
  else Caller Rolls Back (or Crashes)
    Caller->>PG: ROLLBACK (releases lock; VaultedCredential absent)
    Cln->>PG: Acquires lock -> Clear ChangeTracker -> Re-reads (no active credential)
    Cln->>Vault: RevokeSecretAsync(ob.OpaqueSecretReference)
    Cln->>PG: MarkCompleted + SecretAccessAuditLog(CleanupCompleted)
  end
```

### 7.3 Scoped Batch Authorization Decision Flow (`T03`)

```mermaid
flowchart TD
  A["ProcessPendingBatchAsync(executionScope)"] --> B{"executionScope == null?"}
  B -- Yes --> R1["403 ForbiddenException (Fail Closed)"]
  B -- No --> C{"IsTrustedSystemWorker?"}
  C -- Yes --> D["Claim & Dispatch under Trusted System Worker"]
  C -- No --> E{"_auth != null AND IsAuthenticated AND UserId != Empty?"}
  E -- No --> R2["403 ForbiddenException (Fail Closed)"]
  E -- Yes --> F["DB-Authoritative Pre-Claim Revalidation (Active Staff, Perms, Facility, ClientFacilityAccess, Exact Scope)"]
  F -- Fail --> R3["403 ForbiddenException (Zero Events Claimed)"]
  F -- Pass --> G["Phase 1: FOR UPDATE SKIP LOCKED Claim"]
  G --> H["Phase 2 Loop: Per-Event Pre-Dispatch Revalidation"]
  H -- Pass --> I["Dispatch Outside DB Lock -> Phase 3 C03 Fenced Completion"]
  H -- Revoked --> J["Release Remaining Undispatched Leases (CALLER_AUTHORIZATION_REVOKED, Restore AttemptCount, Preserve C03 Fence)"]
```

### 7.4 Deterministic Regression Test Matrix (`T01`–`T03`)

| Test / Scenario | Layer | Verified Outcome |
|---|---|---|
| `T01_ZeroOverlapRotation_DestroysOldExternalSecret_PreservesReplacement_AndIsIdempotent` | Unit + PG-131 Step 18 | Old `v1` destroyed in vault (`null`), `v2` preserved & verifies; repeated sweeps idempotent. |
| `T01_SuccessiveOverlapRotations_DestroysSupersededSecondary_PreservesPrimaryAndValidSecondary` | Unit + PG-131 Step 18 | Superseded `v1` destroyed, current primary `v3` and valid overlap `v2` both preserved & verify. |
| `T01_MismatchedPredictionRef_AndHistoricalIncorrectlySkippedRecovery_WorkSafely` | Unit | Predicted vs actual ref mismatch safely skipped; historical `SkippedCommittedReference` revoked predecessor requeued & destroyed without touching active `v2`. |
| Open Store Tx beyond eligibility -> COMMIT | PostgreSQL 16 (PG-131 Step 19a) | Cleanup worker blocks on lock, then skips on commit; committed secret remains retrievable. |
| Open Store Tx beyond eligibility -> ROLLBACK | PostgreSQL 16 (PG-131 Step 19b) | Cleanup worker blocks on lock, then destroys orphan on rollback (`RetrieveSecretAsync == null`). |
| Open Rotation Tx beyond eligibility -> COMMIT (and ROLLBACK) | PostgreSQL 16 (PG-131 Steps 16 & 19c) | Committed rotation preserves `v2`; rolled-back rotation preserves `v1` and destroys orphaned `v2`. |
| Concurrent cleanup workers on single eligible obligation | PostgreSQL 16 (PG-131 Step 19d) | Barrier-synchronized race yields `Sum(CompletedCount) == 1`, zero state corruption. |
| `T03_FailClosedScopedBatchAuthorization_...` | Unit + PG-131 Step 20 | Null `_auth`, empty `Users`, unauthenticated caller, deactivated Staff, reassigned facility, removed permission, revoked `ClientFacilityAccess`, and scope mismatch all fail closed (`403`); `TrustedSystemWorker` unaffected. |

### 7.5 Final Verified Execution Evidence (Run `48255936711` on `c4087c92c2842a63bc13afeb34c6aa008ded28c5`)

- **`.NET Unit & Security Regression Tests`** (CI Job `148137531884` & local): **1,604 / 1,604 passed** (0 failed, 0 skipped).
- **`rollback-retry`** (`PG-1`–`PG-131` Steps 1–20, CI Job `148137531652`): **Passed**.
- **`MDM-2.6 Live Backend Playwright E2E`** (CI Job `148137532061`): **11 / 11 passed**.
- **Frontend TypeScript & Production Build** (`tsc --noEmit && vite build`, local): **Passed**.
- **Frontend Vitest Suite** (`npx vitest run --maxWorkers=1`, local): **18 / 18 files, 139 / 139 tests passed**.
- **Preserved Constraints:** `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; zero new migrations required; accepted C03 completion fencing untouched; `docs/Phase6_7_8_Discovery.md` and `mapnav/` preserved untracked; `MDM-5.2` not started.
- **Unresolved Limitations (Explicitly Out of Scope for MDM-5.1):** Live cloud HashiCorp Vault / AWS / Azure provisioning remains a Phase 8 deployment responsibility; live statutory and commercial external connectors remain gated under `MDM-5.2`.

---

## 8. Targeted Terminal Residual Closure: T01-R01 & T02-R01

### 8.1 T01-R01 — Starvation-Free Historical Cleanup Recovery
- **Root Cause:** In `CredentialVaultService.ProcessPendingCleanupObligationsAsync`, the historical `SkippedCommittedReference` candidate query applied `.Take(limit)` before excluding obligations whose `OpaqueSecretReference` was still `Active` or `RotatingOverlap`, allowing protected entries ordered earlier to repeatedly fill the batch and starve later stale obligations.
- **Exact Correction:** Added an exact-reference exclusion predicate (`!_db.VaultedCredentials.Any(v => !v.IsDeleted && v.OpaqueSecretReference == o.OpaqueSecretReference && (v.Status == Active || v.Status == RotatingOverlap))`) **before** `.Take(limit)` along with a deterministic `.ThenBy(o => o.Id)` tie-breaker on both candidate queries, while retaining authoritative post-lock obligation and credential revalidation inside `ExecuteWithIntegrationConnectionLockAsync`.
- **Verified Regression:** `Mdm51TerminalT01T03Tests.T01R01_HistoricalSkippedStarvation_ProtectedEntriesOrderedAheadNeverStarveStaleObligations` seeds 4 protected active/overlap obligations ordered ahead of 2 stale obligations with `batchSize = 2`, confirming both stale obligations complete, both stale external secrets are destroyed, all protected active/overlap secrets remain retrievable, and repeated sweeps are idempotent.

### 8.2 T02-R01 — Deterministic PostgreSQL Lock-Contention Verification
- **Synchronization Mechanism:** `Mdm51PostgresCheck` Step 19 uses a dedicated PostgreSQL `pg_locks` probe (`SELECT COUNT(*) FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid WHERE a.datname = current_database() AND l.locktype = 'advisory' AND NOT l.granted`) on an independent Npgsql session with bounded timeouts (`10s` probe / `15s` task await) and `try/finally` guaranteed release of the originating transaction barrier. For each scenario, the test proves the independent cleanup worker reached `pg_advisory_xact_lock`, is actively blocked by the open originating transaction, and has **not** prematurely destroyed the external secret before releasing `COMMIT`/`ROLLBACK`. Zero production locking changes were required.
- **Four Store/Rotate Scenarios & Actual Outcomes (PostgreSQL 16 `PG-131` Steps 19a–19e):**

| Scenario | Lock Contention Proof (`pg_locks`) | Pre-Release Secret Intact | Post-Release Outcome |
|---|---|---|---|
| **19a. Store Commit** | `waitingCount >= 1` & `!cleanupTask.IsCompleted` | Verified retrievable | `SkippedCommittedReference`, `VaultedCredential` `Active`, secret retrievable |
| **19b. Store Rollback** | `waitingCount >= 1` & `!cleanupTask.IsCompleted` | Verified retrievable | `Completed`, zero `VaultedCredential`, orphan destroyed (`null`) |
| **19c. Rotate Commit** | `waitingCount >= 1` & `!cleanupTask.IsCompleted` | Verified retrievable | `SkippedCommittedReference`, new `v2` Primary `Active` & retrievable |
| **19d. Rotate Rollback** | `waitingCount >= 1` & `!cleanupTask.IsCompleted` | Verified retrievable | `Completed`, original `v1` Primary remains `Active` & retrievable, orphaned `v2` destroyed (`null`) |
| **19e. Concurrent Cleanup Workers** | Barrier-synchronized dual workers | N/A | `Sum(CompletedCount) == 1`, orphan destroyed, zero state corruption |

### 8.3 Changed-File Inventory (`8b72eeb27d4cc18b24f4fed64028cfdb646e41a9`)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/CredentialVaultService.cs`
- `tests/Warehouse3PL.UnitTests/Integrations/Mdm51TerminalT01T03Tests.cs`
- `tests/verification/Phase73PostgresCheck/Mdm51PostgresCheck.cs`

### 8.4 Exact Final Verification Evidence (CI Run `48262093693` on `8b72eeb27d4cc18b24f4fed64028cfdb646e41a9`)
- **`.NET Unit & Security Regression Tests`** (CI Job `148158251749` & local): **1,605 / 1,605 passed** (0 failed, 0 skipped).
- **`rollback-retry`** (`PG-1`–`PG-131` Steps 1–20, CI Job `148158252123`): **Passed**.
- **`MDM-2.6 Live Backend Playwright E2E`** (CI Job `148158251959`): **11 / 11 passed**.
- **Frontend TypeScript & Production Build** (`tsc --noEmit && vite build`, local): **Passed**.
- **Frontend Vitest Suite** (`npx vitest run --maxWorkers=1`, local): **18 / 18 files, 139 / 139 tests passed**.
- **Confirmations:** Zero new migrations; accepted `C03` fencing and `T03` authorization untouched; `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; untracked `docs/Phase6_7_8_Discovery.md` and `mapnav/` preserved; `MDM-5.2` not started.
