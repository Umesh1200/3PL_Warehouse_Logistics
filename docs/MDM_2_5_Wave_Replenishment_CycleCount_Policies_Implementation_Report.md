# MDM-2.5 — Wave, Replenishment & Cycle-Count Policies Implementation Report

**Stage:** MDM-2.5 (Wave, Replenishment & Cycle-Count Policies)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Baseline:** `24816abeec96adc23db12f058740d30c3496c270` (`main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`)  
**Migration:** `20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies`  

---

## 1. Executive Summary

MDM-2.5 delivers three typed, tenant-aware operational policy masters — `WavePolicy`, `ReplenishmentPolicy`, and `CycleCountPolicy` — following the established `MDM24-D01` nullable-tenant policy architecture (`IOptionalTenantEntity`, `PolicyScope`, effective date windows, `ConfigRevision`, `Version`, `IsActive`, and soft delete). Each policy master is backed by strict `PolicyMasterAuthorization`, deterministic lock ordering, PostgreSQL `NULLS NOT DISTINCT` + `CHECK` constraints, and direct operational enforcement across Wave Generation (`MDM25-W01`), Forward-Pick Replenishment (`MDM25-R01`), and Cycle Counting (`MDM25-C01`).

---

## 2. Architecture & Schema Overview

```mermaid
flowchart TB
    subgraph PolicyMasters["MDM-2.5 Policy Masters (IOptionalTenantEntity)"]
        WP["WavePolicy<br/>(FacilityDefault | ClientOverride)"]
        RP["ReplenishmentPolicy<br/>(Facility -> Category -> Item)"]
        CCP["CycleCountPolicy<br/>(Facility -> Zone -> Category -> Item)"]
    end

    subgraph Admin["Administration & Guards"]
        PMA["PolicyMasterAuthorization + Mdm25PolicyMasterService"]
        CSM["ConfigurationScopeMapper (MDM-1.5)"]
        DG["ItemMasterDependencyGuard & WarehouseInventoryDependencyGuard"]
    end

    subgraph Ops["Operational Execution Consumers"]
        WOP["MDM25-W01: PickWaveGenerator & Generate/ReleasePickWaveCommand"]
        ROP["MDM25-R01: ReplenishmentService & ReplenishmentTask"]
        COP["MDM25-C01: Create / Record / RequestRecount / Reconcile CycleCount"]
    end

    PMA --> WP & RP & CCP
    CSM --> WP & RP & CCP
    DG --> RP & CCP
    WP --> WOP
    RP --> ROP
    CCP --> COP
```

### Key Schema Additions (`20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies`)
- **`wave_policies`**: `policy_scope`, `client_id` (nullable), `facility_id`, `default_wave_type`, `allowed_wave_type`, `max_orders_per_wave`, `max_order_lines_per_wave`, `max_units_per_wave`, `grouping_criteria`, `allow_partial_allocated_orders`, `auto_release_on_create`, `shipping_cutoff_time_utc`, `picking_method`, `ux_wave_policies_scope_active` (`NULLS NOT DISTINCT`).
- **`replenishment_policies`**: `policy_scope`, `client_id` (nullable), `facility_id`, `item_category_id`, `item_id`, `source_zone_id`, `destination_zone_id`, `min_forward_pick_qty`, `max_forward_pick_qty`, `trigger_threshold_qty`, `replenishment_qty`, `rounding_strategy`, `execution_mode`, `ux_replenishment_policies_scope_active` (`NULLS NOT DISTINCT`).
- **`replenishment_tasks`**: `facility_id`, `client_id`, `replenishment_policy_id`, `item_id`, `source_location_id`, `destination_location_id`, `lot_id`, `requested_qty`, `moved_qty`, `status`, `ux_replenishment_tasks_open_commitment` partial unique index preventing duplicate open commitments on `(facility_id, client_id, item_id, destination_location_id)`.
- **`cycle_count_policies`**: `policy_scope`, `client_id` (nullable), `facility_id`, `zone_id`, `item_category_id`, `item_id`, `count_type`, `abc_class_a/b/c_count_interval_days`, `require_blind_count`, `absolute_qty_tolerance`, `percentage_tolerance`, `tolerance_combination_mode`, `recount_threshold_qty`, `max_recount_attempts`, `require_supervisor_approval`, `allow_auto_reconcile_within_tolerance`, `ux_cycle_count_policies_scope_active` (`NULLS NOT DISTINCT`).
- **`cycle_counts` & `cycle_count_items`**: additive `is_blind_count`, `applied_policy_id`, `recount_count`, and `requires_recount` columns.

---

## 3. Operational Consumer Integrations

### 3.1 `MDM25-W01` — Wave Planning & Release
- `WavePolicy` enforces `PickingMethod == PickingMethod.Discrete` (Batch/Zone/Wave picking execution remains explicitly deferred and rejected).
- `PickWaveGenerator` resolves the active `WavePolicy` (`ClientOverride` > `FacilityDefault`), enforces `AllowedWaveType`, `AllowPartialAllocatedOrders`, `ShippingCutoffTimeUtc`, `GroupingCriteria` (`ByZone`, `ByPriority`, `ByTempClass`, `ByZoneAndTempClass`), `MaxOrdersPerWave` (`Math.Min`), `MaxOrderLinesPerWave`, and `MaxUnitsPerWave`, and honors `AutoReleaseOnCreate`.
- `GeneratePickWaveCommand` and `ReleasePickWaveCommand` serialize under `ExecuteWithOperationalCommitmentLockAsync` + `AcquireScopedIdempotencyLockAsync("WAVE_GEN", ...)` and increment `PickWave.Version`.

### 3.2 `MDM25-R01` — Forward-Pick Replenishment
- Implemented `ReplenishmentService` + `ReplenishmentController` (`/api/v1/inventory/replenishment`) with explicit `POST /evaluate` trigger (no background cron scheduler exists in the codebase).
- Evaluates forward-pick `StockOnHand` below `TriggerThresholdQty`, computes replenishment quantity using `ExactToMax`, `RoundUpToMultiple`, or `FixedQty`, excludes non-released/expired lots (`LotQaStatus.Released`), validates destination safety via `PutawaySafetyValidator.ValidateDestinationSafetyAndCapacityAsync`, and prevents duplicate open tasks.
- Task completion (`POST /tasks/{id}/complete`) atomically moves `StockOnHand.QtyAvailable` from reserve to forward-pick under `AcquireMultiLocationExecutionLocksAsync`, `AcquireSharedItemLifecycleLocksAsync`, and `AcquireStockAllocationLocksAsync`, recording an `InventoryTransaction` (`TxType = Move`, `ReferenceType = "REPLENISHMENT_TASK"`).

### 3.3 `MDM25-C01` — Cycle-Count Policy Enforcement

```mermaid
stateDiagram-v2
    [*] --> InProgress: CreateCycleCountCommand (resolves per-item/client CycleCountPolicy, sets IsBlindCount)
    InProgress --> InProgress: RecordCycleCountItemsCommand (variance >= RecountThresholdQty -> RequiresRecount = true)
    InProgress --> PendingApproval: All items counted & no recounts pending
    PendingApproval --> InProgress: RequestCycleCountRecountCommand (checks MaxRecountAttempts)
    InProgress --> Completed: Auto-reconcile within tolerance (AllowAutoReconcileWithinTolerance)
    PendingApproval --> Completed: ReconcileCycleCountCommand (Supervisor != Counter, updates StockOnHand)
```

- **Blind-count redaction:** `CycleCountPolicyEvaluator` redacts `ExpectedQty` and `VarianceQty` (`null`) for callers without `Permissions.Inventory.Adjust` / `SuperAdmin`.
- **Zero-expected-quantity tolerance:** When `ExpectedQty == 0m`, percentage variance is undefined; `BothWithinTolerance` fails closed on non-zero counts while `EitherWithinTolerance` evaluates `AbsoluteQtyTolerance`.
- **Recount & Supervisor Separation of Duties:** `RequiresRecount` blocks reconciliation until recounted or `MaxRecountAttempts` is reached; `RequireSupervisorApproval` blocks self-approval (`CounterUserId == CurrentUserId` -> `ForbiddenException`); `ReconcileCycleCountCommand` acquires `AcquireScopedIdempotencyLockAsync("CYCLE_COUNT_RECONCILE", ...)` + item lifecycle + stock locks using `await using` disposal.

---

## 4. Verification Summary

| Suite | Scope | Result |
|---|---|---|
| `.NET Unit & HTTP Auth` (`dotnet test Warehouse3PL.slnx`) | Full backend regression + `Mdm25WaveReplenishmentCycleCountTests` | **1,515 / 1,515 passed** |
| `Phase73PostgresCheck` (`Mdm25PostgresCheck.cs`) | Build verified locally; `PG-92`–`PG-97` executed in CI (`rollback-retry` job) | Built cleanly (0 warnings, 0 errors); verified in CI |
| Frontend TypeScript & Vite (`tsc --noEmit`, `npm run build`) | `src/UI/Nexus3PLFrontend` | **Passed** |
| Frontend Vitest (`npx vitest run`) | 13 test files | **111 / 111 passed** |
| Playwright Chromium (`npx playwright test --project=chromium`) | 34 E2E specs | **34 / 34 passed** |
