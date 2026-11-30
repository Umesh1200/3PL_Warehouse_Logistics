# MDM-2.3 — Consolidated Acceptance Remediation Report (R01–R04)

- **Branch:** `feature/phase-7-enterprise-frontend`
- **Baseline:** `dd085f6441ac1fabb9072beb66c02e54dbaf7d5a`
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`
- **Preserved MDM-2.3 Migration:** `20261129093458_MDM2_3_ItemCategoryPackagingAndTracking`
- **Additive Corrective Migration:** `20261130032932_MDM2_3_R01_R04_IntegrityAndSerialization`

---

## 1. R01–R04 Root Causes & Exact Corrections

### MDM23-R01 — Authorization & Tenant Isolation (P0)
- **Root causes:**
  1. `GetItemsQueryHandler`, `GetInventoryLotsQueryHandler`, and `GetInventorySerialsQueryHandler` bypassed `X-Tenant-Id` and `X-Facility-Id` validation when `request.ClientId` was omitted, and did not consistently apply `caller.IsSuperAdmin` / `_currentUser.HasPermission(...)`.
  2. Single-record handlers (`ItemLifecycleHandlers`, `ItemBarcodeHandlers`, `PackagingUnitHandlers`, `ItemCategoryHandlers`, `InventoryLotAndSerialHandlers`) queried the database by `Id` *before* calling `VerifyAuthenticatedCallerAsync` / `ResolveAuthorizedClientScopeAsync`, creating foreign-record existence/ownership disclosure (`404` vs `403` / `400`) and inconsistent Driver rejection (`400` vs `403`).
  3. `ItemsController.AddPackagingUnit` silently overwrote a non-null `command.Id` on `POST` instead of rejecting it.
  4. All 16 mutation handlers authorized only *before* acquiring lifecycle locks, leaving a TOCTOU window.
- **Corrections:**
  - Added `PartnerMasterAuthorization.AuthorizeRecordAccessAsync(...)` (`PartnerMasterAuthorization.cs`) which verifies the DB-backed caller *first* (`Driver` / inactive / unbacked `SuperAdmin` -> `403`), enforces `X-Facility-Id` and `X-Tenant-Id` even when `ClientId` is omitted, enforces DB-backed permissions (`_currentUser.HasPermission` + `caller.Permissions`), and returns an explicit `AuthorizedRecordScope` (`ScopedClientId` or `AllowedClientIdsQuery`).
  - Added `ItemMasterDependencyGuard.ResolveAuthorizedItemClientIdAsync` and `ResolveAuthorizedLotClientIdAsync` so all single-record queries/commands scope their DB lookup inside the caller's authorized tenant/facility set (identical `404 EntityNotFoundException` for foreign existing and non-existent IDs).
  - Added authorization revalidation *inside* every lifecycle lock (`ExecuteWithItemLifecycleLockAsync`, `ExecuteWithClientLifecycleLockAsync`, `ExecuteWithGlobalHierarchyLockAsync`).
  - Updated `ItemsController.AddPackagingUnit` to return `400 BadRequest` when `command.Id.HasValue` is supplied on `POST`.

### MDM23-R02 — Item Lifecycle & Lot QA Serialization (P0)
- **Root causes:**
  1. `ExecuteWithItemLifecycleLockAsync` acquired exclusive `ITEM_LIFECYCLE:{itemId:N}`, while operational commitment handlers (`CreatePurchaseOrderCommand`, `CreateAsnCommand`, `CreateOutboundOrderCommand`, `ImportOutboundOrdersBulkCommand`, `ScanReceiptLineCommand`, `CompleteReceivingSessionCommand`, `AllocationExecutionService`, `TransferInventoryCommand`, `PickExecutionService`, `PackingExecutionService`, `ReturnReceivingService`, `ReconcileCycleCountCommand`) did not acquire shared `ITEM_LIFECYCLE` locks.
  2. `SetInventoryLotQaStatusCommandHandler` transitioned `Lot.QaStatus` without releasing active unpicked allocations or moving physical `StockOnHand` quantities to `QtyOnHold` / `QtyQuarantined`, and `PackingExecutionService` / `TransferInventoryCommand` did not re-check Lot QA/expiry under lock.
  3. `ItemMasterDependencyGuard.HasStockOrOpenCommitmentsAsync` omitted open `ReceiptLines` (including blind receiving), `ReturnReceivingLines`, `CrossDockPlanLines`, and active `PackageLines`.
- **Corrections:**
  - Added `ExecuteWithOperationalCommitmentLockAsync(clientId, facilityIds, itemIds, ...)` and `AcquireSharedItemLifecycleLocksAsync(itemIds)` on `IApplicationDbContext` / `ApplicationDbContext` acquiring sorted, deduplicated shared `ITEM_LIFECYCLE:{itemId:N}` locks.
  - Wired shared `ITEM_LIFECYCLE` locks and authoritative in-lock re-reads across all 12 operational writers.
  - Added explicit Lot QA disposition in `SetInventoryLotQaStatusCommandHandler`: releases active unpicked `InventoryAllocation`s (and cancels pending `PickTask`s), moves `QtyAvailable` -> `QtyOnHold` (`Hold`) or `QtyAvailable + QtyOnHold` -> `QtyQuarantined` (`Quarantine`/`Rejected`), rejects releasing expired lots, and appends `InventoryTransaction` (`StatusChange`) ledger rows.
  - Expanded `ItemMasterDependencyGuard` to cover all 6 stock buckets, open `ReceiptLines` (including blind receiving), `ReturnReceivingLines`, `CrossDockPlanLines`, and open/packed `PackageLines`.

### MDM23-R03 — Barcode, Packaging & UOM Integrity (P0)
- **Root causes:**
  1. `PackagingUnit` lacked `ClientId` and tenant-wide barcode uniqueness; cross-table collisions between `ItemBarcode`, `PackagingUnit.Barcode`, and `Item.NormalizedSku` were unchecked; `CreateItemCommand` and `UpsertPackagingUnitCommand` checked `IsActive` only, permitting historical barcode reuse.
  2. `PackingExecutionService.PackItemAsync` used `FirstOrDefault` on scanned barcodes.
  3. `UpsertPackagingUnitCommandHandler` allowed mutating the base `Each` unit away from `ConversionQty = 1` or `Item.BaseUomCode`, `UpdateItemCommandHandler` did not sync `Each` `UomCode` on `BaseUomCode` change, and `ConvertPackagingQuantityQueryHandler` picked `FirstOrDefault` on ambiguous UOMs and did not block `UomDimension.Count` global fallback.
  4. Empty `uom_definitions`, `currencies`, and `countries` tables bypassed validation even on relational/production DBs.
- **Corrections:**
  - Added `PackagingUnit.ClientId` with composite tenant FK `(client_id, item_id)` -> `items(client_id, item_id)` and permanent unique indexes on `packaging_units(client_id, normalized_barcode)` (`WHERE normalized_barcode IS NOT NULL`) and `item_barcodes(client_id, normalized_barcode_value)`.
  - Centralized cross-table barcode & SKU collision checks in `ItemMasterDependencyGuard.EnsureBarcodeAvailableForItemAsync` and `EnsureSkuDoesNotCollideWithBarcodesAsync`.
  - Updated `LookupItemByBarcodeQueryHandler` and `PackingExecutionService.PackItemAsync` to fail closed on ambiguous scans (`BARCODE_AMBIGUOUS` / `AMBIGUOUS_BARCODE_SCAN`).
  - Enforced base `Each` packaging invariants, atomic `BaseUomCode` sync in `UpdateItemCommandHandler`, `PACKAGING_UOM_AMBIGUOUS` rejection, and `UOM_SKU_SPECIFIC_CONVERSION_REQUIRED` for `Count` UOMs.
  - Updated `ValidateActiveUomCodeAsync`, `ValidateOptionalCountryCodeAsync`, `ValidateRequiredCurrencyAsync`, `ValidateOptionalCurrencyAsync`, and `FacilityReferenceValidationHelper` so empty relational/production catalogs (`IsRelationalDatabase`) never bypass validation.

### MDM23-R04 — Tracking & Category Lifecycle Integrity (P1)
- **Root causes:**
  1. `CompleteReceivingSessionCommandHandler` queried `l.LotNumber == normalizedLot` instead of `l.NormalizedLotNumber == normalizedLot`, did not revalidate lot/expiry/shelf-life at posting time, and posted `Sound` receipts on `Hold`/`Quarantine`/`Rejected`/expired lots into `QtyAvailable`.
  2. `AssignItemCategoryCommandHandler` / `RemoveItemCategoryCommandHandler` only acquired `ITEM_LIFECYCLE`, racing with `SetItemCategoryStatusCommandHandler` / `DeleteItemCategoryCommandHandler` (`GLOBAL_HIERARCHY_RULES`).
  3. `fn_item_categories_prevent_cycle()` lacked a transaction advisory lock, allowing concurrent direct SQL `UPDATE item_categories` statements to miss each other under MVCC.
  4. `Item.IsSerialized = true` could be enabled despite deferred serial execution.
- **Corrections:**
  - `CompleteReceivingSessionCommandHandler` now queries `l.NormalizedLotNumber == normalizedLot`, revalidates `IsLotTracked`, `RequiresExpiryDate`, `MinReceivingShelfLifeDays`, and `ExpirationDate >= ManufactureDate` under lock, rejects `Rejected` lots (`LOT_REJECTED_CANNOT_POST`), and routes `Sound` receipts for `Hold` lots to `QtyOnHold` and `Quarantine`/expired lots to `QtyQuarantined`.
  - `AssignItemCategoryCommandHandler` and `RemoveItemCategoryCommandHandler` now acquire `ExecuteWithGlobalHierarchyLockAsync` outside `ExecuteWithItemLifecycleLockAsync`.
  - Migration `20261130032932_MDM2_3_R01_R04_IntegrityAndSerialization` updates `fn_item_categories_prevent_cycle()` to acquire `pg_advisory_xact_lock(hashtextextended('GLOBAL_HIERARCHY_RULES', 0::bigint))`.
  - `CreateItemCommandHandler` and `UpdateItemCommandHandler` reject enabling `IsSerialized = true` (`SERIAL_TRACKING_NOT_ENABLED`).

---

## 2. Authoritative Scan Identity & Packaging Conversion Rules
1. **Tenant-scoped barcode uniqueness:** `Item.NormalizedSku` (for other items), `ItemBarcode.NormalizedBarcodeValue` (active and historical), and `PackagingUnit.NormalizedBarcode` (active and historical) share one tenant-wide namespace. Historical identifiers are permanently reserved and cannot be reassigned via item creation, barcode add, or packaging upsert.
2. **Operational scan resolution:** `LookupItemByBarcodeQueryHandler` resolves across active `ItemBarcode`, active `PackagingUnit.Barcode`, and non-deleted `Item.NormalizedSku`; any match to `> 1` distinct `ItemId` fails closed (`BARCODE_AMBIGUOUS`). `PackingExecutionService.PackItemAsync` fails closed if a scanned barcode matches `> 1` distinct item on the order (`AMBIGUOUS_BARCODE_SCAN`).
3. **Packaging invariants:** Every item maintains an active `Each` base packaging unit with `ConversionQty == 1` and `UomCode == Item.BaseUomCode`. Deleting or mutating `Each` away from `1` or `BaseUomCode` is blocked. `ConvertPackagingQuantityQueryHandler` requires explicit `FromPackagingUnitId` when multiple active units share `FromUomCode` (`PACKAGING_UOM_AMBIGUOUS`), and restricts global `UomConversion` fallback to physical non-`Count` dimensions (`UOM_SKU_SPECIFIC_CONVERSION_REQUIRED`).

---

## 3. Canonical Lifecycle Lock Ordering
All handlers acquire advisory locks strictly in the following global total order to prevent deadlocks:
1. `GLOBAL_HIERARCHY_RULES` (exclusive for category CRUD & direct SQL cycle trigger; outer lock for item-category assignment/removal)
2. `CLIENT_LIFECYCLE:{clientId:N}` (exclusive for client lifecycle; shared for operational commitments & item lifecycle)
3. `FACILITY_LIFECYCLE:{facilityId:N}` (sorted, deduplicated; shared for operational commitments)
4. `CLIENT_FACILITY_ACCESS:{clientId:N}:{facilityId:N}` (sorted, deduplicated; shared for operational commitments)
5. `ITEM_LIFECYCLE:{itemId:N}` (sorted, deduplicated; exclusive for Item/Barcode/Packaging/LotQA lifecycle mutations; shared for operational commitments)
6. `ZONE_LIFECYCLE` / `LOCATION_LIFECYCLE` / `STOCK_ON_HAND` / `PACKAGE` locks (sorted, deduplicated inside item/facility locks)

---

## 4. Operational Writer Coverage Matrix

| Operational Writer | Shared `ITEM_LIFECYCLE` Lock | In-Lock Re-read & Guard |
|---|---|---|
| `CreatePurchaseOrderCommand` | `ExecuteWithOperationalCommitmentLockAsync(..., itemIds)` | Active `Item` check |
| `CreateAsnCommand` | `ExecuteWithOperationalCommitmentLockAsync(..., itemIds)` | Active `Item` + `PackagingUnit` ownership |
| `CreateOutboundOrderCommand` | `ExecuteWithOperationalCommitmentLockAsync(..., itemIds)` | Active `Item` + `PackagingUnit` ownership |
| `ImportOutboundOrdersBulkCommand` | `ExecuteWithOperationalCommitmentLockAsync(..., itemIds)` | Active `Item` + `PackagingUnit` ownership |
| `ScanReceiptLineCommand` | `ExecuteWithOperationalCommitmentLockAsync(..., [ItemId])` | Active `Item`, lot/expiry/shelf-life |
| `CompleteReceivingSessionCommand` | `AcquireSharedItemLifecycleLocksAsync` | Active `Item`, normalized lot, expiry/shelf-life, QA disposition |
| `AllocationExecutionService` | `AcquireSharedItemLifecycleLocksAsync` | `StockOnHand` + `Lot.QaStatus` / `IsExpired` re-read |
| `ReserveInventoryCommand` | `ExecuteWithItemLifecycleLockAsync` + `AcquireStockAllocationLocksAsync` | Active `Item`, `Lot.QaStatus` / `IsExpired` |
| `TransferInventoryCommand` | `AcquireSharedItemLifecycleLocksAsync` | `StockOnHand` + `Lot.QaStatus` / `IsExpired` re-read |
| `PickExecutionService` | `AcquireSharedItemLifecycleLocksAsync` | Reloaded `Lot.QaStatus` / `IsExpired` |
| `PackingExecutionService` | `AcquireSharedItemLifecycleLocksAsync` | Ambiguity-safe scan + `Lot.QaStatus` / `IsExpired` |
| `ReturnReceivingService` | `AcquireSharedItemLifecycleLocksAsync` | Non-deleted `Item` re-read |
| `ReconcileCycleCountCommand` | `AcquireSharedItemLifecycleLocksAsync` | Serialized cycle-count variance posting |

---

## 5. Additive Migration & Rollback Limitations
- **Additive Migration:** `20261130032932_MDM2_3_R01_R04_IntegrityAndSerialization`
  - Adds `packaging_units.client_id`, backfills from `items.client_id`, runs fail-closed `DO $$` preflight checks for duplicate `item_barcodes`, duplicate `packaging_units.normalized_barcode`, cross-item SKU-vs-barcode collisions, and `item_categories` hierarchy cycles/depth > 64.
  - Installs composite FK `fk_packaging_units_items_client_id_item_id`, permanent unique indexes `ix_packaging_units_client_id_normalized_barcode` and `ix_item_barcodes_client_id_normalized_barcode_value`, and updates `fn_item_categories_prevent_cycle()` with `pg_advisory_xact_lock`.
- **Rollback limitations:** `Down()` drops the new FK/indexes and `packaging_units.client_id`, restoring the MDM-2.3 filtered unique indexes. If duplicate inactive barcodes or cross-item packaging barcodes were never created, `Down()` is cleanly reversible; preflight rejections roll back atomically without partial DDL.

---

## 6. Verification & Deferred Scope
- **Live PostgreSQL 16 (`Mdm23PostgresCheck.cs`, `PG-54`–`PG-75`):** Covers preflight collision rollback/retry, composite tenant FKs, cycle trigger, concurrent SKU race, concurrent reparenting, PO vs deactivation in both orderings, blind receiving dependency, outbound/bulk import restriction, concurrent Lot QA Hold vs `AllocationExecutionService`, concurrent cross-item packaging barcode, `ItemBarcode` vs `PackagingUnit` collision, historical barcode reuse via `CreateItemCommand`, base packaging deletion, ambiguous UOM rejection, mixed-case lot posting without duplicate insert, category assignment vs deactivation, and concurrent direct SQL opposite category reparenting.
- **Deferred Scope (MDM-2.4+):** Full serial-number execution (`IsSerialized = true`), full thermal/hazmat safety-floor integration (MDM-2.4), wave/replenishment/cycle-count policy configuration (MDM-2.5), metadata-driven UI administration (MDM-2.6), and exhaustive performance hardening (MDM-2.7 / Phase 8).


---

## 7. Targeted Final Closure Addendum (F01–F02)

- **Additive Closure Migration:** `20261130070834_MDM2_3_F01_F02_Closure`

### F01 — Authoritative Barcode Namespace
- **Tenant-Scoped Identifier Locking:** Added `AcquireTenantIdentifierLocksAsync(clientId, normalizedIdentifiers)` on `IApplicationDbContext` / `ApplicationDbContext` (`CLIENT_IDENTIFIER:{clientId:N}:{id}` advisory lock on PostgreSQL, `InMemoryTenantIdentifierLocks` semaphore on InMemory) acquired inside `CreateItemCommandHandler`, `AddItemBarcodeCommandHandler`, and `UpsertPackagingUnitCommandHandler`.
- **Immutable Identifier Ownership & Archival:** When `UpsertPackagingUnitCommandHandler` replaces or clears an existing `PackagingUnit.Barcode`, the previous `NormalizedBarcode` is archived into `item_barcodes` (`IsActive = false, IsPrimary = false, PackagingUnitId = entity.Id`), preserving permanent tenant-wide reservation at both application and DB (`ix_item_barcodes_client_id_normalized_barcode_value`) layers.
- **Same-Item Alias Preservation:** Legitimate same-item `Each` aliases (`CreateItemCommand` `PrimaryBarcode` shared by `ItemBarcode` and base `Each` `PackagingUnit`) are preserved when `allowSameItemEachAlias` is enabled for `PackagingUnitLevel.Each`, resolving unambiguously in `LookupItemByBarcodeQueryHandler` and `PackingExecutionService.PackItemAsync`.
- **Database Preflight & Trigger:** `20261130070834_MDM2_3_F01_F02_Closure` preflights cross-item `item_barcodes` vs `packaging_units` collisions (active and historical) and installs `fn_enforce_tenant_barcode_namespace()` triggers on `items`, `item_barcodes`, and `packaging_units` so even direct SQL mutations serialize on `CLIENT_IDENTIFIER` and fail closed on cross-item namespace collisions.

### F02 — Lot QA Disposition & Order Reconciliation
- **Explicit Lot QA Provenance:** Added `QtyQaHeld` (`qty_qa_held`) and `QtyQaQuarantined` (`qty_qa_quarantined`) to `StockOnHand` (with non-negative DB check constraints). `SetInventoryLotQaStatusCommandHandler` and `CompleteReceivingSessionCommandHandler` record Lot QA-originated holds/quarantines in `QtyQaHeld`/`QtyQaQuarantined`. Transitioning a lot to `Released` releases *only* `QtyQaHeld` and `QtyQaQuarantined`, preserving unrelated pre-existing `QtyOnHold` and `QtyQuarantined`.
- **Allocation, Order & Wave Reconciliation:** When a lot transitions to `Hold`, `Quarantine`, or `Rejected`, `SetInventoryLotQaStatusCommandHandler` reconciles active allocations using `alloc.RemainingToPickQuantity` (preserving already-picked quantities and full `InventoryAllocation` history without soft deletion), calls `alloc.Release(...)`, `OutboundOrderLine.Deallocate(...)`, and `OutboundOrder.RecalculateAllocationStatus(...)`, cancels unpicked `PickTask`s, and updates affected `PickWave` states so released demand can be reallocated.
- **Deallocation & Recovery Safety:** Added `StockOnHand.RestoreAllocatedQuantity(quantity)` and wired it into `AllocationExecutionService.ExecuteOrderDeallocationAsync` and `ReleaseAllocationAsync` under `AcquireSharedItemLifecycleLocksAsync` so deallocation never restores restricted or expired lot inventory into `QtyAvailable`.
- **Cross-Facility Authorization:** Non-SuperAdmin facility-scoped Staff are blocked (`403 ForbiddenException`) from performing Lot QA mutations when any affected `StockOnHand` or `InventoryAllocation` belongs to another facility.

### F01–F02 Verification Evidence
- **Unit & HTTP Tests (`Mdm23ItemCategoryPackagingTrackingTests.cs`):** Added `Mdm23_F02_LotQaProvenance_PartialAllocationReconciliation_And_FacilityAuth_Enforced` and extended `Mdm23_R03_R04_Packaging_Barcode_And_SerialBoundary_Enforced` for packaging barcode clearing archival and same-item `Each` alias resolution.
- **Live PostgreSQL 16 (`Mdm23PostgresCheck.cs`, `PG-76`–`PG-82`):** Verified concurrent `ItemBarcode` vs `PackagingUnit` creation across different items, historical packaging barcode replacement archival, same-item `Each` alias lookup, migration preflight rejection of cross-item `ItemBarcode` vs `PackagingUnit` legacy collisions, Lot `Hold -> Released` provenance preservation, partially picked allocation reconciliation + order reallocation, and facility-scoped Staff cross-facility QA rejection.
