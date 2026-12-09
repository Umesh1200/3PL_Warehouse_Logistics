# MDM-5.1 — Final Acceptance Correction Report (C01–C03)

- **Repository:** `Umesh1200/3PL_Warehouse_Logistics`
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Correction Starting Baseline:** `9d18163355a700aa0fb2edaa49a988f96799c955`
- **CI-Verified Implementation SHA (C01–C03 + C01-R01/C02-R01):** `2be5a92d515c0d025d400f3d2e7ed3bff0aee755`
- **Verified CI Run:** [Run `48246060295`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48246060295) — **Success (3/3 required jobs passed)**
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
