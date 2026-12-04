# MDM-3.3 — Consolidated Acceptance Remediation Report (R01–R03)

**Date:** December 4, 2026  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Prior Baseline:** `13f6ba5bb050bc60743c45e0f629f2b98a300f30`  
**R01–R03 Implementation SHA:** `6c17ec34e989a114ed1d935c2a2b25294f621a7f` ([CI Run #47278381165](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47278381165))  
**F01–F03 Final Implementation SHA:** `c43ff6ffb2f00dc6569010914aac7bed79a6ed14` (core F01–F03 implementation `5ebc6bcc32103bb3de5005d3b9869653abd35033` + `PG-121`–`PG-125` verification scope alignment `c43ff6ffb2f00dc6569010914aac7bed79a6ed14`)  
**C01 Final Micro-Patch Implementation SHA:** `d99923ced3e9fea58eb8e7aa1fa02399e205fbbe` (initial C01 `105ba3894028c62c1700ea5c8f7e7629f9fb68de` + rating consumer integration `fc040ba55a8bb2c7312f1eb34d2c1a4b7aa78c9a` + final transaction integrity closure `d99923ced3e9fea58eb8e7aa1fa02399e205fbbe`)  
**Final Verified CI Run:** [GitHub Actions Run #47310178460](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47310178460) — `completed / success` (`3/3` jobs passed)  
**Migrations Added:** `0` (all accepted migrations preserved unchanged)  
**Status:** Submitted for MDM-3.3 Final Independent Acceptance Gate

---

## 1. Remediation Summary (R01–R03)

### R01 — Effective Facility Authorization
- **[`BillingAuthorization.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Security/BillingAuthorization.cs):**
  - Enforces header consistency (`X-Tenant-Id`, `X-Facility-Id`) even when request identifiers are omitted, and resolves `ScopedFacilityId` from `X-Facility-Id` for `SuperAdmin` when body/query `FacilityId` is omitted.
  - Excludes revoked `ClientFacilityAccess` records (`!a.RevokedAtUtc.HasValue`) and requires `FacilityAccessStatus.Active && !a.RevokedAtUtc.HasValue` for scoped Staff mutations.
  - Blocks facility-scoped Staff from mutating client-wide (`FacilityId == null`) rate cards, schedules, or billing periods (`403 Forbidden`), preserving explicitly authorized platform-wide administration for `SuperAdmin`.
- **[`RateCardsController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/RateCardsController.cs) & [`BillingController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/BillingController.cs):**
  - Applied authoritative `scope.ScopedClientId` and `scope.ScopedFacilityId` throughout listing, source lookup, unrated activities, batch rating, storage reconciliation, effective schedule/rate lookup, preview, and committed billing calls.
  - Validated parent `RateCard.DefaultFacilityId` together with `Schedule.FacilityId` (`schedule.FacilityId ?? schedule.RateCard.DefaultFacilityId`) across nested schedule/line endpoints and filtered `GetById` schedules for scoped Staff.

### R02 — Billing Period and Activity Integrity
- **[`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs):**
  - Explicit `BillingPeriodId` attachment now validates `ClientId`, `Status == BillingPeriodStatus.Open` (rejecting `Locked`, `Closed`, and `Invoiced`), `BillingPeriod.FacilityId`, and `OccurredAtUtc` within `[StartDateUtc, EndDateUtc]`.
  - Automatic period resolution filters `(!p.FacilityId.HasValue || p.FacilityId.Value == request.FacilityId)` and rejects ambiguous open periods at the same specificity tier.
  - Period attachment (`RecordActivityAsync`) and lifecycle mutations (`LockBillingPeriodAsync`, `ReopenBillingPeriodAsync`, `CloseBillingPeriodAsync`) serialize on `ExecuteWithInvoiceSequenceLockAsync` using `billingPeriodId`.
- **[`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs), [`RatingEngineService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RatingEngineService.cs) & [`StorageBillingService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/StorageBillingService.cs):**
  - Restricted unlinked-activity period inclusion strictly to `a.BillingPeriodId == null` so activities explicitly assigned to another period are never pulled in by overlapping occurrence dates.
  - Enforced `BillingPeriod.FacilityId` in preview, billing execution, batch rating, and spend reconciliation.
  - Rejected partial facility-filtered billing runs against client-wide periods whenever uninvoiced activities exist at other facilities (`PARTIAL_FACILITY_BILLING_FOR_CLIENT_WIDE_PERIOD`).

### R03 — Rate Schedule Scope, Lifecycle & Contract Gap Note
- **[`RateCardService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RateCardService.cs):**
  - Normalized effective pricing scope via `Schedule.FacilityId ?? RateCard.DefaultFacilityId` consistently across `AddScheduleAsync`, `ActivateScheduleAsync`, `GetEffectiveScheduleAsync`, `GetEffectiveRateLineAsync`, and lifecycle transitions (`SupercedeRateCardAsync`, `ArchiveRateCardAsync`, `ExpireScheduleAsync`, `SupercedeScheduleAsync`, `ArchiveScheduleAsync`), all serialized under `RATE_CARD_SCHEDULE` advisory locks with post-lock state revalidation.
  - Rejected ambiguous active effective schedules (`AMBIGUOUS_EFFECTIVE_RATE_SCHEDULE`) instead of selecting by arbitrary version ordering.
  - **Effective-Date Boundary Convention:** Preserved inclusive UTC interval matching `[EffectiveFromUtc, EffectiveToUtc]` (`EffectiveFromUtc <= occurredAtUtc && (!EffectiveToUtc.HasValue || EffectiveToUtc.Value >= occurredAtUtc)`).
  - **Contractual Facility-Specific Pricing Gap:** `RateCard.DefaultFacilityId` is enforced as the authoritative facility-binding contract field (preventing facility-bound rate cards from leaking to other facilities during rating/storage billing). However, neither `RateCard` nor `Client` currently defines a `RequiresFacilitySpecificPricing` boolean field; therefore, while `RateCardsController` exposes `requireFacilitySpecific` on lookup endpoints, automatic enforcement of facility-only pricing on client-wide (`DefaultFacilityId == null`) rate cards during background rating/storage runs remains deferred unless a dedicated contract flag is introduced in a future stage.

---

## 2. Verification & CI Evidence
- **Local Targeted `.NET` Billing Tests (`FullyQualifiedName~Billing`):** `128/128` passed (`Failed: 0, Passed: 128, Skipped: 0, Total: 128, Duration: 28 s`), including [`Mdm33BillingAndRateCardApisTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm33BillingAndRateCardApisTests.cs).
- **Local `Phase73PostgresCheck` Build:** `0 Warning(s), 0 Error(s)`.
- **GitHub Actions CI ([Run #47278381165](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47278381165)) on `6c17ec34e989a114ed1d935c2a2b25294f621a7f` (`3/3` jobs passed):**
  - **`.NET Unit & Security Regression Tests` (`144857627668`):** `completed / success` — `Passed! - Failed: 0, Passed: 1552, Skipped: 0, Total: 1552, Duration: 1 m 9 s`.
  - **`MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`144857627354`):** `completed / success` — `2 passed (32.3s)`.
  - **`rollback-retry` (`144857627667`):** `completed / success` — `PG-1` through `PG-120` passed, including `[PASS] PG-120: MDM-3.3 RateCardsController & BillingController HTTP authorization, concurrent schedule overlap lock, dry-run isolation, and concurrent billing run idempotency passed.` (covering concurrent inherited vs explicit facility schedule overlap in [`Mdm33PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm33PostgresCheck.cs)).

---

## 3. Final Consolidated Closure Remediation (F01–F03)

### 3.1 Root Causes & Implemented Corrections

| Finding | Root Cause | Implemented Correction | Changed Files |
| :--- | :--- | :--- | :--- |
| **F01 — Client-Wide Billing Lifecycle Authorization** | `ExecuteBillingRun` passed `allowClientWideForScopedStaffMutation: true` and did not check `period.FacilityId`, allowing facility-scoped Staff to seal a client-wide (`FacilityId == null`) period when only their facility had activities. `CreatePeriod`, `RecordActivity`, `RecordActivitiesBatch`, and `ReconcilePeriodSpend` also forwarded raw request values or allowed scoped Staff to target client-wide periods. | Controller (`ExecuteBillingRun`, `PreviewBillingRun`, `CreatePeriod`, `RecordActivity`, `RecordActivitiesBatch`, `RateActivitiesBatch`, `ReconcilePeriodSpend`) now loads `period` first, enforces `period.FacilityId` for committed runs (`allowClientWideForScopedStaffMutation: request.DryRun`), constructs normalized scoped requests from `scope.ScopedClientId` / `scope.ScopedFacilityId`, and `BillingRunService` enforces the same guard at the service boundary via `ICurrentUserContext`. | [`BillingController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/BillingController.cs), [`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs) |
| **F02 — Authoritative Post-Lock State** | `BillableActivityService.RecordActivityAsync` tracked `BillingPeriod` pre-lock, causing EF Core's identity map to serve stale pre-lock state inside `ExecuteWithInvoiceSequenceLockAsync` and risking stale idempotency checks. | Replaced pre-lock `BillableActivity` and `BillingPeriod` discovery queries with `.AsNoTracking()` projections (`{ Id, ClientId, EndDateUtc, FacilityId }`), re-verified `(ClientId, IdempotencyKey)` and fresh `.AsNoTracking()` `BillingPeriod` state (`ClientId`, `Status == Open`, `FacilityId`, `[StartDateUtc, EndDateUtc]`) inside the lock, preserving caller-owned tracked entities. | [`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs) |
| **F03 — Complete Rate-Card Lifecycle Serialization** | `RateCardService` tracked `RateCard` / `RateCardSchedule` pre-lock and lacked a parent aggregate lock, allowing parent archival/supersession vs schedule creation/activation, cross-facility concurrent schedule additions (`Version` allocation), and line mutations vs lifecycle transitions to race. | Replaced all pre-lock queries with `.AsNoTracking()` projections, introduced deterministic two-level locking (`RATE_CARD_AGGREGATE` -> `RATE_CARD_SCHEDULE` with normalized `Schedule.FacilityId ?? RateCard.DefaultFacilityId`), and revalidated both parent `RateCard` and `RateCardSchedule` state + historical `BillableActivities` references inside the locks. | [`RateCardService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RateCardService.cs) |

### 3.2 Authorization & Deterministic Lock-Order Matrices

- **Billing Authorization Matrix:**
  - `SuperAdmin` (DB-verified): platform-wide financial administration (`ClientId` / `FacilityId` / client-wide `FacilityId == null` periods & rate cards).
  - Facility-scoped `Staff` (DB-verified `AssignedFacilityId` + active, non-revoked `ClientFacilityAccess`): restricted to `AssignedFacilityId` on all reads and mutations; **rejected (`403 Forbidden`)** on committed billing runs, spend reconciliation, period lifecycle mutations, or rate-card/schedule mutations targeting client-wide (`FacilityId == null`) resources; allowed `DryRun` preview (`runs/preview`) strictly scoped to `AssignedFacilityId`.
  - `Client` user (DB-verified `ClientId`): self-scoped read-only (`billing:view`); all mutations rejected (`403 Forbidden`).
- **Deterministic Lock Acquisition Order:**
  - **Rate-Card Domain:** `Level 1: RATE_CARD_AGGREGATE (ClientId, RateCardId)` -> `Level 2: RATE_CARD_SCHEDULE (ClientId, EffectiveFacilityScope ?? "ALL", Currency)`.
  - **Billing Period & Invoicing Domain:** `PERIOD:{BillingPeriodId}` -> `DISPUTE:{DisputeId}` -> `INVOICE:{InvoiceId}` -> `INVSEQ:{ClientId}:{FiscalYear}:{Prefix}` (via `ExecuteWithInvoiceSequenceLockAsync`).

### 3.3 Deterministic PostgreSQL Concurrency Evidence (`PG-121`–`PG-125`)
All 5 deterministic concurrency tests in [`Mdm33PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm33PostgresCheck.cs) passed against live PostgreSQL 16 in CI Run [#47282975856](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47282975856):
- **`PG-121`:** Facility-scoped Staff committed billing against a client-wide period (with activities only at their assigned facility) rejected (`403 Forbidden`); scoped preview allowed; period `Open`, activity `Rated`/`InvoiceId == null`, and invoice/sequence counts preserved.
- **`PG-122`:** Concurrent `RecordActivityAsync` vs `LockBillingPeriodAsync` across independent scopes serialized cleanly with fresh post-lock `Status == Open` validation and zero activities attached to a `Locked` period.
- **`PG-123`:** Parent `RateCard` archival vs explicit facility schedule creation & activation serialized under `RATE_CARD_AGGREGATE` lock; post-archive schedule creation rejected.
- **`PG-124`:** Concurrent schedule additions across `FacA` and `FacB` under the same parent `RateCard` allocated distinct sequential versions `[1, 2]` with zero duplicate-key failures or lost writes.
- **`PG-125`:** Pricing-line mutation (`AddLineAsync`) vs `ArchiveScheduleAsync` serialized cleanly; post-archive line addition rejected.

### 3.4 Complete Regression Counts & Repository Preservation
- **`.NET` Full Regression Suite (Local & CI Job `144872802794`):** `1,552/1,552` passed (`0` failed, `0` skipped; Duration: `2 m 13 s` in CI).
- **Frontend Vitest Regression Suite (`src/UI/Nexus3PLFrontend`):** `14/14` test files passed (`122/122` tests passed).
- **PostgreSQL 16 + Redis 7 (`rollback-retry` CI Job `144872802807`):** `PG-1` through `PG-125` passed (`[PASS] PG-118`, `PG-119`, `PG-120`, `PG-121`, `PG-122`, `PG-123`, `PG-124`, `PG-125`).
- **Live Backend Playwright E2E (CI Job `144872802377`):** `2/2` passed (`30.7s`).
- **Repository & Migration Preservation:** `0` new migrations added; all accepted migrations, `main` / `origin/main` (`a198f02090194ce4d59dec2941c89d519757f4b4`), and untracked `docs/Phase6_7_8_Discovery.md` / `mapnav/` preserved untouched. `MDM-3.4` has not been started.
- **Remaining Contractual Limitation:** `RateCard.DefaultFacilityId` enforces facility-bound contracts during rating and storage billing, while client-wide contracts (`DefaultFacilityId == null`) still have no `RequiresFacilitySpecificPricing` boolean column in the current schema (lookup endpoints support `requireFacilitySpecific` query enforcement).

---

## 4. C01 Final Closure Micro-Patch

### 4.1 Post-Lock Tracked Entity Reload & Rating Serialization
- **[`IApplicationDbContext.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Interfaces/IApplicationDbContext.cs) & [`ApplicationDbContext.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/ApplicationDbContext.cs):**
  - Added `ReloadTrackedEntityIfUnchangedAsync<TEntity>(TEntity entity, CancellationToken)` (`entry.State == EntityState.Unchanged` -> `await entry.ReloadAsync(...)`) so post-lock queries inside reused `DbContext` instances always validate against fresh committed database state without clearing `ChangeTracker` or discarding unrelated pending `Added`/`Modified` changes.
- **[`RateCardService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RateCardService.cs):**
  - Applied `ReloadTrackedEntityIfUnchangedAsync` inside locks across `AddScheduleAsync`, `AddLineAsync`, `ActivateRateCardAsync`, `ActivateScheduleAsync`, `SupercedeRateCardAsync`, `ArchiveRateCardAsync`, `ExpireScheduleAsync`, `SupercedeScheduleAsync`, and `ArchiveScheduleAsync`.
  - Converted overlap, line-uniqueness, and historical `BillableActivities` checks inside locks to `.AsNoTracking()`, and computed authoritative `Version` in `AddScheduleAsync` from `RateCardSchedules.AsNoTracking().MaxAsync(...) + 1` to eliminate stale navigation-collection dependency.
- **[`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs), [`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs) & [`RatingEngineService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RatingEngineService.cs):**
  - Added post-lock `ReloadTrackedEntityIfUnchangedAsync` on `BillingPeriod` in `LockBillingPeriodAsync`, `ReopenBillingPeriodAsync`, `CloseBillingPeriodAsync`, and `ExecuteBillingRunAsync`.
  - Serialized `RatingEngineService.RateActivityAsync` under `RATE_CARD_AGGREGATE` -> `RATE_CARD_SCHEDULE` locks inside `ExecuteInTransactionAsync` with `ReloadTrackedEntityIfUnchangedAsync(activity)` and fresh `.AsNoTracking()` schedule/rate-card validation.

### 4.2 Extended PostgreSQL & Unit Regression Evidence (`C01`)
- **[`Mdm33PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm33PostgresCheck.cs) (`PG-121`–`PG-125`):**
  - **`PG-121`:** Verified explicit `InvoiceSequences` (`LastSequenceNumber`) preservation before and after rejected committed runs (both explicit and omitted `facilityId` for facility-scoped Staff).
  - **`PG-122`:** Forced the period-lock winner (`LockBillingPeriodAsync`) and committed billing execution winner (`ExecuteBillingRunAsync`) before waiting `RecordActivityAsync` validation, confirming serialization and zero post-lock attachments.
  - **`PG-123`:** Verified stale-tracked Context A (`AddScheduleAsync`) -> Context B (`ArchiveRateCardAsync`) -> Context A (`ActivateScheduleAsync`) is rejected (`InvalidDomainStateException`) with `RateCard == Archived` and `Schedule == Draft` persisted in PostgreSQL.
  - **`PG-124`:** Verified both persisted `RateCardSchedule` rows and distinct versions `[1, 2]` in PostgreSQL.
  - **`PG-125`:** Verified concurrent `RateActivityAsync` vs `AddLineAsync` and post-rating line mutation rejection while preserving historical `UnitPrice`.
- **Unit Test ([`Mdm33BillingAndRateCardApisTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm33BillingAndRateCardApisTests.cs)):** Added `C01_RateCardService_ReloadsTrackedEntitiesPostLock_WithoutClearingPendingChanges`, proving post-lock rejection alongside preserved `EntityState.Added` pending changes.
- **Final Verified C01 Baseline (CI Run [#47294915576](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47294915576)):**
  - **`.NET` Full Regression Suite (`144911982783`):** `1,553/1,553` passed (`0` failed, `0` skipped; `1 m 15 s` in CI).
  - **PostgreSQL 16 + Redis 7 (`rollback-retry`, `144911983064`):** `PG-1` through `PG-125` passed (`ALL PHASE 7.3, 7.4.0A, 7.4.0B & 7.4.0C POSTGRESQL VERIFICATIONS PASSED CLEANLY!`).
  - **Live Backend Playwright E2E (`144911983269`):** `2/2` passed (`37.7s`).
  - **Frontend Vitest Regression Suite (`src/UI/Nexus3PLFrontend`):** `14/14` test files passed (`122/122` tests passed).

### 4.4 Final Transaction Integrity Closure
- **Atomic Batch Rating ([`RatingEngineService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RatingEngineService.cs)):**
  - Restored atomic `RateActivitiesBatchAsync` commit semantics inside a single `ExecuteInTransactionAsync` (joining caller-owned transactions when `HasActiveTransaction == true`), while preserving missing-rate reporting and skipped-activity counts.
  - Acquires all distinct `RATE_CARD_AGGREGATE` locks (sorted by `RateCardId`) before all distinct `RATE_CARD_SCHEDULE` locks (sorted by `EffectiveScope, Currency`), reloads tracked activities, revalidates effective pricing precedence under lock (with clean retry before mutation if precedence changes outside a caller-owned transaction), and commits once via `SaveChangesAsync`.
- **Consolidated Billing-Period Attachment & Cross-Domain Lock Order ([`BillingPeriodAttachmentHelper.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingPeriodAttachmentHelper.cs)):**
  - Unified `BillingPeriod` resolution and post-lock validation (`ClientId`, `FacilityId`, `[StartDateUtc, EndDateUtc]`, and permitted status) across [`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs), [`HandlingActivityIngestionService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/HandlingActivityIngestionService.cs), and [`StorageBillingService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/StorageBillingService.cs) (`ReconcilePeriodSpendCommitmentAsync`).
  - `HandlingActivityIngestionService` now serializes period attachment under `ExecuteWithInvoiceSequenceLockAsync` (`Status == Open` only) before optional `AutoRate` (`BillingPeriod/INVSEQ -> RATE_CARD_AGGREGATE -> RATE_CARD_SCHEDULE`).
  - `StorageBillingService.ReconcilePeriodSpendCommitmentAsync` now serializes under `ExecuteWithInvoiceSequenceLockAsync` -> `CommercialRatingExecutor.ExecuteWithRateScheduleLockAsync`, explicitly permitting pre-close reconciliation for `Open` and `Locked` periods and rejecting `Closed` and `Invoiced` periods.
- **Final Verified Closure Baseline (CI Run [#47310178460](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47310178460)):**
  - **Unit Tests ([`Mdm33BillingAndRateCardApisTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm33BillingAndRateCardApisTests.cs)):** Added `C01_BatchRating_RollsBackAtomically_WhenFailureOccursAfterFirstRatingCalculation` and `C01_HandlingIngestionAndMinSpend_EnforcePeriodAttachmentAndLockIntegrity`.
  - **`.NET` Full Regression Suite (`144963230063`):** `1,556/1,556` passed (`0` failed, `0` skipped; `1 m 38 s` in CI).
  - **PostgreSQL 16 + Redis 7 (`rollback-retry`, `144963230420`):** `PG-1` through `PG-125` passed, including `PG-122c` (handling ingestion vs forced period lock) and `PG-125h` (minimum-spend reconciliation on `Locked` vs `Closed` period).
  - **Live Backend Playwright E2E (`144963230496`):** `2/2` passed (`30.3s`).
  - **Frontend Vitest Regression Suite (`src/UI/Nexus3PLFrontend`):** `14/14` test files passed (`122/122` tests passed).

### 4.3 Remaining Rating Consumer Integration & Storage Fallback Attribution
- **Consolidated Transactional Rating Execution ([`CommercialRatingExecutor.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/CommercialRatingExecutor.cs)):**
  - Extracted shared `ExecuteWithRateScheduleLockAsync` and `RateSingleActivityAsync` enforcing `RATE_CARD_AGGREGATE` -> `RATE_CARD_SCHEDULE` lock ordering, fresh `.AsNoTracking()` schedule/rate-card revalidation, effective-precedence revalidation (with bounded retry outside caller-owned transactions so locks never invert or accumulate across multi-activity operations), currency validation, and `ReloadTrackedEntityIfUnchangedAsync` for caller-tracked entities.
  - Added `.AsNoTracking()` to [`RateCardService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RateCardService.cs) effective-schedule/rate-line discovery (`GetEffectiveScheduleAsync`, `GetEffectiveRateLineAsync`).
  - Integrated [`RatingEngineService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RatingEngineService.cs) (`RateActivityAsync`, `RateActivitiesBatchAsync`), [`HandlingActivityIngestionService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/HandlingActivityIngestionService.cs) (`AutoRate`), and [`StorageBillingService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/StorageBillingService.cs) (`RateDailyStorageSnapshotAsync`, `ReconcilePeriodSpendCommitmentAsync`) onto `CommercialRatingExecutor`.
- **Storage Fallback Attribution:**
  - `StorageBillingService.ResolveStoragePricingScheduleAsync` normalizes effective facility scope (`Schedule.FacilityId ?? RateCard.DefaultFacilityId`) before falling back to client-wide storage schedules, and `RateDailyStorageSnapshotAsync` persists the actual pricing schedule's `RateCardId`, `RateCardScheduleId`, `RateCardVersion`, `Currency`, and `RateCardTierId` onto every generated storage `BillableActivity`.
- **Extended `PG-125` & Unit Verification (CI Run [#47302345442](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47302345442)):**
  - Extended [`Mdm33PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm33PostgresCheck.cs) (`PG-125c`–`PG-125g`) covering batch rating vs rate-card archival, batch rating vs pricing-line mutation, storage rating vs schedule archival, minimum-spend reconciliation vs rate-card archival, and storage fallback pricing attribution + historical schedule protection.
  - Added `C01_StorageFallback_AttributesActualClientWideSchedule_AndProtectsHistoricalUse` in [`Mdm33BillingAndRateCardApisTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm33BillingAndRateCardApisTests.cs).
  - **`.NET` Full Regression Suite (`144936759704`):** `1,554/1,554` passed (`0` failed, `0` skipped; `1 m 22 s` in CI).
  - **PostgreSQL 16 + Redis 7 (`rollback-retry`, `144936759511`):** `PG-1` through `PG-125` passed (`ALL PHASE 7.3, 7.4.0A, 7.4.0B & 7.4.0C POSTGRESQL VERIFICATIONS PASSED CLEANLY!`).
  - **Live Backend Playwright E2E (`144936759908`):** `2/2` passed (`29.7s`).
  - **Frontend Vitest Regression Suite (`src/UI/Nexus3PLFrontend`):** `14/14` test files passed (`122/122` tests passed).

### 4.4 Final Transaction Integrity Closure
- **Atomic Batch Rating ([`RatingEngineService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RatingEngineService.cs)):**
  - Restored atomic `RateActivitiesBatchAsync` commit semantics inside a single `ExecuteInTransactionAsync` (joining caller-owned transactions when `HasActiveTransaction == true`), while preserving missing-rate reporting and skipped-activity counts.
  - Acquires all distinct `RATE_CARD_AGGREGATE` locks (sorted by `RateCardId`) before all distinct `RATE_CARD_SCHEDULE` locks (sorted by `EffectiveScope, Currency`), reloads tracked activities, revalidates effective pricing precedence under lock (with clean retry before mutation if precedence changes outside a caller-owned transaction), and commits once via `SaveChangesAsync`.
- **Consolidated Billing-Period Attachment & Cross-Domain Lock Order ([`BillingPeriodAttachmentHelper.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingPeriodAttachmentHelper.cs)):**
  - Unified `BillingPeriod` resolution and post-lock validation (`ClientId`, `FacilityId`, `[StartDateUtc, EndDateUtc]`, and permitted status) across [`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs), [`HandlingActivityIngestionService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/HandlingActivityIngestionService.cs), and [`StorageBillingService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/StorageBillingService.cs) (`ReconcilePeriodSpendCommitmentAsync`).
  - `HandlingActivityIngestionService` now serializes period attachment under `ExecuteWithInvoiceSequenceLockAsync` (`Status == Open` only) before optional `AutoRate` (`BillingPeriod/INVSEQ -> RATE_CARD_AGGREGATE -> RATE_CARD_SCHEDULE`).
  - `StorageBillingService.ReconcilePeriodSpendCommitmentAsync` now serializes under `ExecuteWithInvoiceSequenceLockAsync` -> `CommercialRatingExecutor.ExecuteWithRateScheduleLockAsync`, explicitly permitting pre-close reconciliation for `Open` and `Locked` periods and rejecting `Closed` and `Invoiced` periods.
- **Final Verified Closure Baseline (CI Run [#47310178460](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47310178460)):**
  - **Unit Tests ([`Mdm33BillingAndRateCardApisTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm33BillingAndRateCardApisTests.cs)):** Added `C01_BatchRating_RollsBackAtomically_WhenFailureOccursAfterFirstRatingCalculation` and `C01_HandlingIngestionAndMinSpend_EnforcePeriodAttachmentAndLockIntegrity`.
  - **`.NET` Full Regression Suite (`144963230063`):** `1,556/1,556` passed (`0` failed, `0` skipped; `1 m 38 s` in CI).
  - **PostgreSQL 16 + Redis 7 (`rollback-retry`, `144963230420`):** `PG-1` through `PG-125` passed, including `PG-122c` (handling ingestion vs forced period lock) and `PG-125h` (minimum-spend reconciliation on `Locked` vs `Closed` period).
  - **Live Backend Playwright E2E (`144963230496`):** `2/2` passed (`30.3s`).
  - **Frontend Vitest Regression Suite (`src/UI/Nexus3PLFrontend`):** `14/14` test files passed (`122/122` tests passed).
