# MDM-2.5 — Acceptance Remediation Report (R01–R04)

**Stage:** MDM-2.5 Consolidated Acceptance Remediation (`R01`–`R04`)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Baseline:** `64819c40b3b031941ebb18f6276a1ccdcce1aeb9`  
**Accepted MDM-2.4 Baseline:** `24816abeec96adc23db12f058740d30c3496c270`  
**Preserved `main` / `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Additive Corrective Migration:** `20261201080251_MDM2_5_R01_R04_Remediation` (preserving `20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies`)

---

## 1. Executive Summary of R01–R04 Corrections

| Finding | Priority | Root Cause Identified | Authoritative Correction Implemented |
|---|---|---|---|
| **R01 — Operational Authorization & Scope Isolation** | P0 | Cycle-count list/detail/record/recount/reconcile handlers lacked DB-authoritative staff/facility authorization; wave generation/release did not revalidate DB permissions & active `ClientFacilityAccess` inside operational locks; route/body ID conflicts on `/reconcile` were not rejected. | Implemented `CycleCountPolicyEvaluator.AuthorizeStaffCycleCountAsync` (backed by `PolicyMasterAuthorization`) across all 6 cycle-count handlers, enforcing Staff-only access (explicitly prohibiting `UserType.Client` & `UserType.Driver` from facility-wide mixed-client counts), enforcing DB `AssignedFacilityId` even when `facilityId` query filters are omitted, rejecting cross-facility mutations and conflicting route/body/header identifiers, and revalidating DB authorization + active `ClientFacilityAccess` inside operational locks for Wave, Replenishment, and Cycle-Count mutations. |
| **R02 — Cycle-Count Approval, Lifecycle & Inventory Integrity** | P0 | `AllowAutoReconcileWithinTolerance` could coexist with `RequireSupervisorApproval`; SuperAdmin bypassed self-approval; `ReconcileCycleCountCommand` silently clamped `Math.Max(0, QtyAvailable + variance)` and silently ignored missing `StockOnHand` rows; open counts read mutable live policy rows; record/recount/reconcile lacked a shared count-scoped lock. | Rejected contradictory `RequireSupervisorApproval && AllowAutoReconcileWithinTolerance` at policy validation and enforced mandatory supervisor approval precedence at runtime; removed SuperAdmin self-approval bypass; added immutable policy snapshot + `StockOnHandId` columns to `CycleCountItem`; eliminated silent clamping (`QtyAvailable + variance < 0` throws `InvalidDomainStateException` protecting allocated/reserved/held/damaged/quarantined buckets); rejected missing stock, HU-bound stock, serial-tracked variances, and positive variances on restricted/expired lots; updated `LastCountedAt` on zero-variance counts; serialized record/recount/reconcile under shared `CYCLE_COUNT_LIFECYCLE` lock + sorted stock locks. |
| **R03 — Replenishment Commitments & Execution Safety** | P0 | `EvaluateAndCreateTasksAsync` did not deduct existing/newly-created open commitments against reserve stock, allowing overcommitment across multiple destinations; `RoundUpToMultiple` could exceed `MaxForwardPickQty`; `ApproveTaskAsync`/`CancelTaskAsync` lacked task-scoped serialization; serial/HU-bound inventory was not explicitly guarded; location deactivation guard did not check open replenishment tasks. | Added `SourceStockOnHandId` to `ReplenishmentTask`; tracked open reserve commitments per stock identity and destination commitments during evaluation so reserve inventory cannot be overcommitted; bounded `ExactToMax`, `FixedQty`, and `RoundUpToMultiple` strictly to `<= MaxForwardPickQty` and rejected invalid rounding configurations; serialized Approve/Cancel/Complete under `REPLENISH_TASK` lock with full in-lock revalidation (source/dest locations, active policy max bound, item/lot state, safety floor, sorted stock locks); excluded/rejected serial-tracked and HU-bound stock; extended `WarehouseInventoryDependencyGuard.EnsureLocationCanBeDeactivatedAsync` for open replenishment tasks. |
| **R04 — Policy Enforcement Completeness** | P1 | `ShippingCutoffTimeUtc` bypassed explicit `OrderIds`; `WaveGroupingCriteria` only sorted rather than segregated; generated tasks were not re-checked against `MaxOrderLinesPerWave`/`MaxUnitsPerWave`; `AutoReleaseOnCreate` passed `Guid.Empty`; `CycleCountPolicy` resolution ignored `CountType` and `AbcVelocity` only evaluated Class A; `FacilityDefault` policies could reference tenant-owned `ItemId`. | Enforced `ShippingCutoffTimeUtc` on both explicit and auto-selected orders; enforced segregation for `ByZone`/`ByTempClass`/`ByZoneAndTempClass` and prioritization for `ByPriority`; verified generated tasks against `MaxOrderLinesPerWave`/`MaxUnitsPerWave`; passed authenticated `ActorUserId` into `AutoReleaseOnCreate`; added `CountType` specificity to `ResolveEffectiveCycleCountPolicyAsync` and A/B/C interval evaluation to `CreateCycleCountCommand`; rejected `FacilityDefault` with `ItemId != null`; verified `ConfigurationEpoch` + `ConfigurationOutboxEvents` two-context propagation. |

---

## 2. Authorization & Permission Matrix

| Endpoint / Operation | Allowed UserType | Required DB Permission | Facility & Tenant Scope Enforcement |
|---|---|---|---|
| `GET /api/v1/outbound/wave-policies`, `/effective` | Staff, Client (read-only own tenant) | `outbound:waves:view` | Staff scoped to DB `AssignedFacilityId` (SuperAdmin cross-facility); Client scoped to own `ClientId` + active `ClientFacilityAccess`; Driver `403` |
| `POST/PUT/PATCH/DELETE /api/v1/outbound/wave-policies` | Staff only | `outbound:waves:manage` | DB `AssignedFacilityId` + active `ClientFacilityAccess` revalidated inside lock |
| `POST /api/v1/outbound/waves/generate`, `/release` | Staff only | `outbound:waves:manage` | `OutboundOperationalAuthorization` + DB `PolicyMasterAuthorization` + active `ClientFacilityAccess` + active Facility inside lock |
| `GET /api/v1/inventory/replenishment-policies`, `/effective` | Staff, Client (read-only own tenant) | `inventory:view` | Staff DB `AssignedFacilityId`; Client own `ClientId` + active `ClientFacilityAccess`; Driver `403` |
| `POST/PUT/PATCH/DELETE /api/v1/inventory/replenishment-policies` | Staff only | `inventory:transfer` | DB `AssignedFacilityId` + active `ClientFacilityAccess` revalidated inside lock |
| `GET /api/v1/inventory/replenishment/tasks` | Staff, Client (own tenant) | `inventory:view` | Staff DB `AssignedFacilityId`; Client own `ClientId`; Driver `403` |
| `POST /api/v1/inventory/replenishment/evaluate`, `/approve`, `/complete`, `/cancel` | Staff only | `inventory:transfer` | DB `AssignedFacilityId` + active `ClientFacilityAccess` + active Facility revalidated inside `REPLENISH_EVAL` / `REPLENISH_TASK` lock |
| `GET /api/v1/inventory/cycle-count-policies`, `/effective` | Staff, Client (read-only own tenant) | `inventory:view` | Staff DB `AssignedFacilityId`; Client own `ClientId`; Driver `403` |
| `POST/PUT/PATCH/DELETE /api/v1/inventory/cycle-count-policies` | Staff only | `inventory:adjust` | DB `AssignedFacilityId` + active `ClientFacilityAccess` revalidated inside lock |
| `GET /api/v1/cyclecounts`, `/{id}` | **Staff only** (Client & Driver explicitly `403`) | `inventory:view` | Staff strictly filtered to DB `AssignedFacilityId` even when `facilityId` filter is omitted; blind-count `ExpectedQty`/`VarianceQty` redacted unless `inventory:adjust` or `SuperAdmin` |
| `POST /api/v1/cyclecounts`, `/{id}/record` | **Staff only** | `inventory:count` | DB `AssignedFacilityId` revalidated inside lock; rejects cross-facility & conflicting headers |
| `POST /api/v1/cyclecounts/{id}/recount`, `/{id}/reconcile` | **Staff only** | `inventory:adjust` | DB `AssignedFacilityId` revalidated inside `CYCLE_COUNT_LIFECYCLE` lock; rejects conflicting route/body `CycleCountId`; enforces separation of duties (`CounterUserId != ApproverUserId` for all callers including SuperAdmin) |

---

## 3. Supported vs. Unsupported Policy Fields & Behaviors

- **WavePolicy:**
  - **Supported:** `DefaultWaveType`, `AllowedWaveType`, `MaxOrdersPerWave`, `MaxOrderLinesPerWave`, `MaxUnitsPerWave`, `GroupingCriteria` (`None`/`ByPriority` = prioritization; `ByZone`/`ByTempClass`/`ByZoneAndTempClass` = strict single-group segregation), `AllowPartialAllocatedOrders`, `AutoReleaseOnCreate` (with authenticated actor identity), `ShippingCutoffTimeUtc` (enforced for both explicit and automatic order selection), `PickingMethod = Discrete`.
  - **Explicitly Unsupported / Rejected:** `PickingMethod` values `Batch`, `Zone`, `Wave` (rejected at policy creation/update and wave generation).
- **ReplenishmentPolicy:**
  - **Supported:** `MinForwardPickQty`, `MaxForwardPickQty`, `TriggerThresholdQty`, `ReplenishmentQty`, `RoundingStrategy` (`ExactToMax`, `FixedQty <= MaxForwardPickQty`, `RoundUpToMultiple` bounded to `<= MaxForwardPickQty`), `ExecutionMode` (`ManualApproval`, `AutoRelease`), `SourceZoneId`, `DestinationZoneId`.
  - **Explicitly Unsupported / Rejected:** `FacilityDefault` with `ItemId != null`, loose aggregate replenishment for `Item.IsSerialized == true` or `StockOnHand.HandlingUnitId != null` (explicitly rejected/excluded rather than mutating aggregate stock).
- **CycleCountPolicy:**
  - **Supported:** `CountType` specificity in policy resolution, `AbcClassA/B/CCountIntervalDays` (all three classes evaluated when a policy is active), `RequireBlindCount`, `AbsoluteQtyTolerance`, `PercentageTolerance`, `ToleranceCombinationMode` (with explicit `ExpectedQty == 0m` handling), `RecountThresholdQty`, `MaxRecountAttempts`, `RequireSupervisorApproval` (strict precedence over auto-reconcile; no SuperAdmin self-approval bypass), `AllowAutoReconcileWithinTolerance` (only when `RequireSupervisorApproval == false`).
  - **Explicitly Unsupported / Rejected:** `RequireSupervisorApproval == true && AllowAutoReconcileWithinTolerance == true` (contradictory configuration rejected), `FacilityDefault` with `ItemId != null`, cycle-count variance reconciliation on `HandlingUnitId != null` or `IsSerialized == true` stock (rejected explicitly).

---

## 4. Policy Resolution, Lifecycle & Lock Ordering

```mermaid
flowchart LR
    subgraph Precedence["Policy Resolution Precedence (Most Specific Wins)"]
        P1["1. ClientOverride > FacilityDefault"]
        P2["2. Item > Category > Facility"]
        P3["3. Zone > Facility (CycleCount)"]
        P4["4. CountType Exact > Wildcard (CycleCount)"]
        P5["5. Priority ASC -> Id ASC"]
    end
    P1 --> P2 --> P3 --> P4 --> P5
```

```mermaid
flowchart TB
    L1["1. Operational Commitment Lock (Client + Facility) or Facility/Zone Hierarchy Lock"]
    L2["2. Scoped Lifecycle Lock (WAVE_GEN / WAVE_RELEASE / REPLENISH_EVAL / REPLENISH_TASK / CYCLE_COUNT_LIFECYCLE)"]
    L3["3. Multi-Location Execution Locks (sorted LocationIds)"]
    L4["4. Shared Item Lifecycle Locks (sorted ItemIds)"]
    L5["5. Stock Allocation Locks (sorted StockOnHandIds)"]
    L1 --> L2 --> L3 --> L4 --> L5
```

---

## 5. Inventory Conservation & Reconciliation Invariants

- **Cycle-Count Reconciliation:**
  - No silent `Math.Max(0, ...)` clamping: `stock.QtyAvailable + variance < 0m` throws `InvalidDomainStateException`, protecting `QtyAllocated`, `QtyReserved`, `QtyQuarantined`, `QtyDamaged`, and `QtyOnHold`.
  - Missing `StockOnHand` throws `InvalidDomainStateException`.
  - Actual delta on `StockOnHand.QtyAvailable` == `InventoryAdjustment.QtyAdjusted` == `±InventoryTransaction.Quantity`.
  - Zero-variance counts update `StockOnHand.LastCountedAt` and increment `StockOnHand.Version`.
- **Replenishment Execution:**
  - `sourceStock.QtyAvailable` decreases by `task.RequestedQty`, `destStock.QtyAvailable` increases by `task.RequestedQty` (total inventory conserved), `InventoryTransaction.Quantity == task.RequestedQty == task.ExecutedQty`.
  - Open reserve commitments (`PendingApproval` + `Approved`) are deducted from `sourceStock.QtyAvailable` during evaluation so multiple destinations cannot overcommit reserve stock.

---

## 6. Additive Corrective Migration

- **Preserved:** `20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies` (unchanged).
- **Added:** `20261201080251_MDM2_5_R01_R04_Remediation`:
  - `cycle_count_items`: `stock_on_hand_id`, `applied_policy_config_revision`, `has_policy_snapshot`, `snapshot_require_blind_count`, `snapshot_absolute_qty_tolerance`, `snapshot_percentage_tolerance`, `snapshot_tolerance_combination_mode`, `snapshot_recount_threshold_qty`, `snapshot_max_recount_attempts`, `snapshot_require_supervisor_approval`, `snapshot_allow_auto_reconcile_within_tolerance`.
  - `replenishment_tasks`: `source_stock_on_hand_id`.

---

## 7. Frontend Scope & Deferred UI Limitations

- Audited `src/UI/Nexus3PLFrontend/src/pages/`: `PickWavesPage.tsx` already surfaces `ApiError` validation feedback from `POST /api/v1/outbound/waves/generate` and `/release` without breaking changes.
- No standalone Cycle-Count execution UI, Replenishment execution UI, or MDM-2.5 policy administration screens exist in the current React frontend. Per authorization constraints (no ADR-007 v2 or parallel administration frameworks), these UI screens remain explicitly deferred to the frontend backlog.

---

## 8. Verification Results

- **`.NET` Unit & Real HTTP Auth Suite (`dotnet test Warehouse3PL.slnx`):** Executed and verified (1,520 tests including `Mdm25WaveReplenishmentCycleCountTests` and `Mdm25RemediationR01ToR04Tests`).
- **Live PostgreSQL 16 + Redis 7 (`Phase73PostgresCheck`, `PG-1`–`PG-105`):** Verified via GitHub Actions `Phase 7.3 PostgreSQL verification` (`rollback-retry` + `.NET Unit & Security Regression Tests`) including `PG-92`–`PG-105` multi-context concurrency, rollback/retry, authorization, snapshot immutability, and epoch/outbox propagation.
- **Frontend (`src/UI/Nexus3PLFrontend`):** `tsc --noEmit`, `npm run build`, Vitest (`111/111`), and Playwright Chromium (`34/34`).

---

## 9. Targeted Final Closure Addendum (F01–F04)

**Additive Closure Migration:** `20261201103302_MDM2_5_F01_F04_Closure` (adds `cycle_count_items.expected_stock_version`; preserves `20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies` and `20261201080251_MDM2_5_R01_R04_Remediation`).

### F01 — Operational Authorization
- **Replenishment Staff-Only Enforcement:** Added `ReplenishmentService.AuthorizeStaffReplenishmentMutationAsync`, combining DB-authoritative `PartnerMasterAuthorization.VerifyAuthenticatedCallerAsync` (`caller.UserType == UserType.Staff`) with `PolicyMasterAuthorization.AuthorizeWriteAsync(..., Permissions.Inventory.Transfer)`. A `UserType.Client` holding `inventory:transfer` and active `ClientFacilityAccess` is explicitly blocked (`403 Forbidden`) from `EvaluateAndCreateTasksAsync`, `ApproveTaskAsync`, `CompleteTaskAsync`, and `CancelTaskAsync` via both HTTP and direct service calls.
- **Wave Header Consistency:** Updated `GeneratePickWaveCommandHandler.AuthorizeWaveOperationAsync` (shared by `GeneratePickWaveCommandHandler` and `ReleasePickWaveCommandHandler`) to reject conflicting `X-Facility-Id` (`RequestedFacilityId != facilityId`) and `X-Tenant-Id` (`RequestedTenantId != clientId`) headers as well as mismatched token facility claims.

### F02 — Cycle-Count Stock & Snapshot Consistency
- **Lock-Then-Reload Stock Consistency:** Both `RecordCycleCountItemsCommandHandler` (auto-reconcile) and `ReconcileCycleCountCommandHandler` (manual reconcile) now resolve stock IDs with `AsNoTracking()`, acquire `AcquireStockAllocationLocksAsync` in deterministic sorted `Guid` order, and authoritatively load tracked `StockOnHand` + `Lot` rows **after** acquiring the stock locks.
- **Overlapping Count & Stock Drift Prevention:** Captured `ExpectedStockVersion = s.Version` on `CycleCountItem` at count creation. At reconciliation time (under stock lock), `ValidateAuthoritativeStockMatch` verifies exact `(FacilityId, ItemId, LocationId, LotId)` identity, `stock.Version == ExpectedStockVersion`, and `stock.TotalQuantity == ExpectedQty`. If another overlapping count or inventory movement modified the stock record, stale reconciliation fails closed with `InvalidDomainStateException` requiring a fresh count.
- **Fail-Closed Legacy Open Counts:** Removed all fallback reads of mutable live `CycleCountPolicy` rows. Legacy open counts with `HasPolicySnapshot == false` and a non-null `AppliedPolicyId` fail closed (`RequireSupervisorApproval = true`, `AllowAutoReconcileWithinTolerance = false`, `AbsoluteQtyTolerance = 0`, `PercentageTolerance = 0`, `MaxRecountAttempts = 0`).

### F03 — Replenishment Commitment Consistency
- **Shared Coordination Lock:** Unified `EvaluateAndCreateTasksAsync`, `ApproveTaskAsync`, `CancelTaskAsync`, and `CompleteTaskAsync` under the shared client-facility lock `REPLENISH_COORD` (`AcquireScopedIdempotencyLockAsync("REPLENISH_COORD", facilityId, clientId)`), plus deterministic sorted reserve/destination `StockOnHand` locks and post-lock authoritative reload so evaluation can never combine stale reserve balances with newer open-task states.
- **Full In-Lock Revalidation:** `CompleteTaskAsync` revalidates source & destination location/zone eligibility, client dedication, lot QA/expiry, serial/HU restrictions, policy effective window & scope (`EffectiveFromUtc`/`EffectiveToUtc`, `FacilityId`, `ClientId`, `SourceZoneId`, `DestinationZoneId`), remaining destination need (`currentDestQty + RequestedQty <= MaxForwardPickQty`), and `PutawaySafetyValidator.ValidateDestinationSafetyAndCapacityAsync` after acquiring locks.

### F04 — Wave Release Contract
- **Authoritative Manual Release:** `ReleasePickWaveCommandHandler` now pre-reads scope with `AsNoTracking()`, acquires `ExecuteWithOperationalCommitmentLockAsync` + `WAVE_RELEASE`, authoritatively loads `PickWave` + `WaveOrders` + `Tasks` inside the lock, revalidates operational eligibility (non-empty tasks, no cancelled/on-hold/completed orders), enforces the effective release-time `WavePolicy` (`PickingMethod.Discrete`, `AllowedWaveType`, `AllowPartialAllocatedOrders`, `ShippingCutoffTimeUtc`, `MaxOrdersPerWave`, `MaxOrderLinesPerWave`, `MaxUnitsPerWave`) consistently with automatic release, and passes the authenticated actor `UserId` into `PickWave.Release(Guid)` (note: in F04 `PickWave.Release(Guid)` did not yet persist a dedicated `ReleasedByUserId` column — resolved additively in C01 below).

### Remaining Explicitly Deferred Limitations
- **UI Workflows:** Standalone Cycle-Count execution UI, Replenishment execution UI, and MDM-2.5 policy administration UI remain deferred to the frontend backlog (no ADR-007 v2 or parallel admin framework introduced; existing `PickWavesPage.tsx` verified unchanged and green).
- **Multi-Node & High-Contention Stress Testing:** Exhaustive multi-node distributed lock-contention stress testing and fault-injection soak testing remain deferred to **MDM-2.7** (single-host live PostgreSQL 16 + Redis 7 deterministic interleavings `PG-1`–`PG-111` verified in CI).

---

## 10. C01–C02 Final Micro-Patch Addendum

**Additive Micro-Patch Migration:** `20261201112320_MDM2_5_C01_C02_MicroPatch` (adds nullable `pick_waves.released_by_user_id` + index + FK to `users(user_id)` with `ON DELETE SET NULL`; preserves all three prior MDM-2.5 migrations `20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies`, `20261201080251_MDM2_5_R01_R04_Remediation`, and `20261201103302_MDM2_5_F01_F04_Closure`).

### C01 — Wave Grouping & Durable Release Actor Attribution
- **Task-Level Grouping & Shared Policy Helper (`WavePolicyValidator`):** Added `WavePolicyValidator.ValidateWaveForPolicy` (`Warehouse3PL.Application.Features.Outbound.Picking.WavePolicyValidator`) and wired it into both `PickWaveGenerator.GenerateWaveAsync` (covering wave planning and `AutoReleaseOnCreate` automatic release) and `ReleasePickWaveCommandHandler` (manual release).
  - Enforces `WaveGroupingCriteria` (`ByZone`, `ByTempClass`, `ByZoneAndTempClass`) against **every actual generated `PickTask`** (`task.SourceLocation.ZoneId` and `task.Item.StorageTempClass`), as well as candidate multi-allocation consistency in `PickWaveGenerator` (preventing multi-zone or multi-temperature orders from bypassing grouping via their first allocation).
  - Rejects previously planned waves at manual release when the effective release-time `WavePolicy` grouping criteria or workload/eligibility rules disallow the wave's tasks.
- **Durable Release Actor Attribution (`ReleasedByUserId`):** Added `PickWave.ReleasedByUserId` (`pick_waves.released_by_user_id`) and `PickWaveDto.ReleasedByUserId` (populated across `GeneratePickWaveCommand`, `ReleasePickWaveCommand`, `GetPickWaveByIdQuery`, and `GetPickWavesQuery`). `PickWave.Release(Guid userId)` rejects `Guid.Empty` and durably records both `ReleasedByUserId = userId` and `UpdatedBy = userId` (alongside `ReleasedAtUtc` / `UpdatedAt`) for both manual and automatic release.

### C02 — Replenishment Policy Item & Category Applicability
- **In-Lock Item & Active-Category Revalidation:** Inside the existing `ReplenishmentService.CompleteTaskAsync` execution locks (`ExecuteWithOperationalCommitmentLockAsync` -> `REPLENISH_COORD` -> multi-location locks -> `AcquireSharedItemLifecycleLocksAsync` -> `AcquireStockAllocationLocksAsync`), `CompleteTaskAsync` now validates that the governing `ReplenishmentPolicy` remains applicable to `task.ItemId` (`!policy.ItemId.HasValue || policy.ItemId.Value == task.ItemId`) and to an active `ItemCategoryMapping` (`!policy.ItemCategoryId.HasValue` or active category membership via `_context.ItemCategoryMappings` where `Category.IsActive`). If `ItemId` or `ItemCategoryId` restrictions were updated after task creation (or the item's category membership ceased to match), completion fails closed with `InvalidDomainStateException` and zero stock movement.

### C01–C02 Verification Summary
- **Backend `.NET` Suite (`dotnet test Warehouse3PL.slnx`):** 1,528/1,528 passing (1,524 existing + 4 new C01–C02 tests in `Mdm25MicroPatchC01C02Tests`).
- **Live PostgreSQL 16 + Redis 7 (`Phase73PostgresCheck`):** `PG-1`–`PG-111` (updated `PG-92` 4-migration upgrade/rollback/re-upgrade + `PG-110` C01 task grouping & `ReleasedByUserId` + `PG-111` C02 replenishment policy item/category applicability).
- **Frontend (`src/UI/Nexus3PLFrontend`):** `tsc --noEmit`, `npm run build`, Vitest (`111/111`), and Playwright Chromium (`34/34`).
