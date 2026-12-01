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
