# MDM-2.5 — Wave, Replenishment & Cycle-Count Policies Specification

**Stage:** MDM-2.5 (Wave, Replenishment & Cycle-Count Policy Masters)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Baseline:** `24816abeec96adc23db12f058740d30c3496c270` (Accepted MDM-2.4)

---

## 1. Discovery Summary: Existing Capabilities & Gaps

| Domain | Existing Capabilities | Identified Gaps Addressed in MDM-2.5 |
|---|---|---|
| **Wave Generation & Picking** | `PickWave`, `PickWaveOrder`, `PickTask`, `PickWaveGenerator`, `PickTaskGenerator`, `SerpentineRouteOptimizer`, `GeneratePickWaveCommand`, `ReleasePickWaveCommand`, `PickWavesController`. | `PickWaveGenerator` hardcodes `MaxOrders = 20`, has no max lines/units caps, no cutoff filtering, no grouping criteria policy, and no advisory/pessimistic locks preventing concurrent duplicate order/allocation wave assignment. `PickExecutionService` & `PickTaskGenerator` only support `PickingMethod.Discrete` (batch/zone/wave task consolidation remains deferred). |
| **Replenishment** | `WarehouseZoneType.PickFace`, `InventoryMovementEventType.Replenishment`, `TransferInventoryCommand`, `PutawaySafetyValidator`, `OperationalSafetyFloorValidator`, `StockOnHand`, `InventoryTransaction`. | No `ReplenishmentPolicy` or `ReplenishmentTask` entity, no min/max forward-pick evaluation, no duplicate open commitment prevention, and no replenishment execution endpoint. |
| **Cycle Counting** | `CycleCount`, `CycleCountItem`, `CreateCycleCountCommand`, `RecordCycleCountItemsCommand`, `ReconcileCycleCountCommand`, `CycleCountsController`, `LocationLockType.CycleCount`. | `CreateCycleCountCommand` hardcodes `AbcVelocity.A` `.Take(100)`, has no `CycleCountPolicy` resolution, `CycleCountType.Blind` does not redact `ExpectedQty`/`VarianceQty`, no recount workflow/threshold, no tolerance enforcement, no separation-of-duties check on reconciliation, and no `AcquireStockAllocationLocksAsync` on reconcile. |

---

## 2. Shared Policy Architecture (`MDM24-D01` Alignment)

All three policy masters (`WavePolicy`, `ReplenishmentPolicy`, `CycleCountPolicy`) implement `IOptionalTenantEntity` (`Guid? ClientId`) and `PolicyScope` (`FacilityDefault` when `ClientId == null`, `ClientOverride` when `ClientId != null`):

- **No Synthetic Sentinels:** `Guid.Empty` is rejected (`400 BadRequest` / `ValidationException`).
- **Lifecycle & Versioning:** `IsActive`, `EffectiveFromUtc`, `EffectiveToUtc` (`EffectiveToUtc >= EffectiveFromUtc`), `ConfigRevision` (incremented on mutation), and optimistic concurrency `uint Version`.
- **Database Integrity:** `CHECK` constraints enforce `(client_id IS NULL AND policy_scope = 'FacilityDefault') OR (client_id IS NOT NULL AND policy_scope = 'ClientOverride')`, positive/non-negative thresholds, and `NULLS NOT DISTINCT` active-scope unique indexes.
- **Authorization & Locking (`PolicyMasterAuthorization` + `PolicyMasterService`):**
  - Reuses DB-authoritative `PolicyMasterAuthorization` (rejecting Driver, forged SuperAdmin, missing DB facility assignment, conflicting `X-Tenant-Id`/`X-Facility-Id` headers, and Client attempts to mutate `FacilityDefault`).
  - Preserves strict lock order: `GlobalHierarchy` (when category-scoped) -> `OperationalCommitment` / `FacilityHierarchy` -> `ZoneLifecycle` -> `LocationLifecycle` (where applicable), with in-lock reference revalidation.
- **Configuration Consistency (`ConfigurationScopeMapper`):** All three entities are registered in `ConfigurationScopeMapper` to atomically increment `ConfigurationScopeEpochs` and emit `ConfigurationInvalidationEvent` outbox records.

---

## 3. `WavePolicy` (`MDM25-W01`)

- **Fields:** `FacilityId`, `ClientId?`, `PolicyScope`, `Name`, `DefaultWaveType` (`PickWaveType`), `AllowedWaveType` (`PickWaveType?`), `MaxOrdersPerWave` (`> 0`), `MaxOrderLinesPerWave` (`> 0` nullable), `MaxUnitsPerWave` (`> 0` nullable), `GroupingCriteria` (`WaveGroupingCriteria`: `None`, `ByZone`, `ByPriority`, `ByTempClass`, `ByZoneAndTempClass`), `AllowPartialAllocatedOrders`, `AutoReleaseOnCreate`, `ShippingCutoffTimeUtc` (`TimeSpan?`), `PickingMethod` (`PickingMethod.Discrete` only), `Priority`, `EffectiveFromUtc`, `EffectiveToUtc`, `ConfigRevision`, `IsActive`, `Version`.
- **Deferred Modes:** `PickingMethod.Batch`, `PickingMethod.Zone`, and `PickingMethod.Wave` remain explicitly rejected (`ValidationException`) because `PickTaskGenerator` and `PickExecutionService` only execute 1-to-1 discrete `PickTask`s.
- **Consumer Integration (`PickWaveGenerator` / `GeneratePickWaveCommandHandler` / `ReleasePickWaveCommandHandler`):**
  - Acquires `ExecuteWithOperationalCommitmentLockAsync(clientId, [facilityId])` (or `ExecuteWithFacilityHierarchyLockAsync`) + `AcquireScopedIdempotencyLockAsync("WAVE_GEN", facilityId, clientId)` so concurrent wave generation cannot assign the same `OutboundOrder` or `InventoryAllocation` twice.
  - Enforces effective `MaxOrdersPerWave` (request `MaxOrders` cannot exceed policy `MaxOrdersPerWave`), `MaxOrderLinesPerWave`, `MaxUnitsPerWave`, `AllowedWaveType`, `AllowPartialAllocatedOrders`, `ShippingCutoffTimeUtc`, and `AutoReleaseOnCreate`.

---

## 4. `ReplenishmentPolicy` & `ReplenishmentTask` (`MDM25-R01`)

- **Policy Fields:** `FacilityId`, `ClientId?`, `PolicyScope`, `ItemCategoryId?`, `ItemId?`, `SourceZoneId?`, `DestinationZoneId?`, `Name`, `MinForwardPickQty` (`>= 0`), `MaxForwardPickQty` (`>= MinForwardPickQty` and `> 0`), `TriggerThresholdQty` (`>= MinForwardPickQty` and `<= MaxForwardPickQty`), `ReplenishmentQty` (`> 0` nullable), `RoundingStrategy` (`ExactToMax`, `RoundUpToMultiple`, `FixedQty`), `ExecutionMode` (`ManualApproval`, `AutoRelease`), `Priority`, `EffectiveFromUtc`, `EffectiveToUtc`, `ConfigRevision`, `IsActive`, `Version`.
- **Operational Flow:**
  1. `EvaluateReplenishmentCommand` (`POST /api/v1/inventory/replenishment/evaluate`) evaluates eligible forward-pick locations (`PickFace` zone or `IsPickable && IsStorable`), resolves effective `ReplenishmentPolicy` (`Client+Item > Client+Category > Client > Facility+Item > Facility+Category > Facility`), checks current `StockOnHand` + open `ReplenishmentTask` commitments (blocking duplicate open tasks per `(FacilityId, ClientId, ItemId, DestinationLocationId)`).
  2. Selects eligible reserve `StockOnHand` (`QtyAvailable > 0`, `Lot.QaStatus == Released`, `!Lot.IsExpired`, `!IsLocked`, `!IsDamaged`), validates `PutawaySafetyValidator` & `OperationalSafetyFloorValidator` (thermal, hazmat, client dedication, mixed SKU/lot), and creates `ReplenishmentTask` (`PendingApproval` or `Approved`).
  3. `ApproveReplenishmentTaskCommand` (`POST /api/v1/inventory/replenishment/{id}/approve`) and `CompleteReplenishmentTaskCommand` (`POST /api/v1/inventory/replenishment/{id}/complete`) execute under `AcquireMultiLocationExecutionLocksAsync` + `AcquireStockAllocationLocksAsync` + `AcquireSharedItemLifecycleLocksAsync`, moving `StockOnHand.QtyAvailable` and appending `InventoryTransaction` (`TxType = Move`, `ReferenceType = "REPLENISHMENT_TASK"`).
  - **Limitation:** No background cron scheduler exists in the API host; evaluation is triggered via the explicit `POST /api/v1/inventory/replenishment/evaluate` endpoint.

---

## 5. `CycleCountPolicy` (`MDM25-C01`)

- **Policy Fields:** `FacilityId`, `ClientId?`, `PolicyScope`, `ZoneId?`, `ItemCategoryId?`, `ItemId?`, `Name`, `CountType` (`CycleCountType?`), `AbcClassACountIntervalDays`, `AbcClassBCountIntervalDays`, `AbcClassCCountIntervalDays`, `RequireBlindCount`, `AbsoluteQtyTolerance` (`>= 0`), `PercentageTolerance` (`0..100`), `ToleranceCombinationMode` (`EitherWithinTolerance`, `BothWithinTolerance`), `RecountThresholdQty` (`>= 0` nullable), `MaxRecountAttempts` (`>= 0`), `RequireSupervisorApproval`, `AllowAutoReconcileWithinTolerance`, `Priority`, `EffectiveFromUtc`, `EffectiveToUtc`, `ConfigRevision`, `IsActive`, `Version`.
- **Zero Expected Quantity Rule:** When `ExpectedQty == 0m`, percentage variance is undefined (`0%` if `CountedQty == 0m`, infinite otherwise): `BothWithinTolerance` fails whenever `CountedQty != 0m`; `EitherWithinTolerance` passes only when `Math.Abs(variance) <= AbsoluteQtyTolerance`.
- **Operational Flow:**
  - `CreateCycleCountCommand`: Resolves effective `CycleCountPolicy` per `(FacilityId, ClientId, ZoneId, ItemCategoryId, ItemId)` and sets `CycleCount.IsBlindCount` and `AppliedPolicyId`.
  - `GetCycleCountByIdQuery` / `GetCycleCountsQuery`: Redacts `ExpectedQty` and `VarianceQty` (`null`) when `IsBlindCount == true` and caller lacks `Permissions.Inventory.Adjust` (or while count is open for counters).
  - `RecordCycleCountItemsCommand`: Enforces status (`Scheduled`/`InProgress`), evaluates `RecountThresholdQty` / tolerances, increments `RecountCount`, transitions to `PendingApproval` (or auto-reconciles if `AllowAutoReconcileWithinTolerance == true` and within tolerance).
  - `RequestCycleCountRecountCommand` (`POST /api/v1/cyclecounts/{id}/recount`): Enforces `MaxRecountAttempts` and resets item(s) to recountable state.
  - `ReconcileCycleCountCommand`: Acquires `AcquireSharedItemLifecycleLocksAsync` + `AcquireStockAllocationLocksAsync`, enforces `RequireSupervisorApproval` (separation of duties: `CounterUserId != _currentUser.UserId`) and tolerance/recount completion, prevents duplicate reconciliation via `IsReconciled` + concurrency `Version`, and writes `InventoryAdjustment` + `InventoryTransaction`.
