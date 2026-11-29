# MDM-2.3 — Item, Category, Packaging & Tracking Masters Specification

**Workstream:** Nexus3PL Enterprise Master Data Management (MDM-2)  
**Stage:** MDM-2.3 — Item, Category, Packaging & Tracking Masters  
**Authoritative Baseline:** `c78bbf002b90f9d18884d07ff6640248347fb5d3` (MDM-2.2 Accepted Closure)  
**Additive Migration:** `20261129093458_MDM2_3_ItemCategoryPackagingAndTracking`

---

## 1. Domain Scope & Entity Relationship Diagram (ERD)

MDM-2.3 completes the authoritative Catalog & Tracking master data layer while preserving all existing primary keys, foreign keys, stock ledger balances, and historical shipment snapshots:
- **`Item` (`items`)**: Client-owned SKU master with normalized SKU uniqueness, `BaseUomCode` (`UomDefinition`), `UnitPriceCurrencyCode` (`CurrencyMaster`), `CountryOfOrigin` (`CountryProfile`), `HsTariffCode`, `StackabilityFactor`, `AllowPlanarRotation`, structured `HazardClassification`, `StorageTempClass`, shelf-life bounds (`ShelfLifeDays`, `MinReceivingShelfLifeDays`, `MinShippingShelfLifeDays`), and tracking flags (`IsLotTracked`, `IsSerialized`, `RequiresExpiryDate`).
- **`ItemCategory` (`item_categories`) & `ItemCategoryMapping` (`item_category_mappings`)**: Platform-managed self-referencing category hierarchy with normalized codes, sibling uniqueness (`NULLS NOT DISTINCT`), cycle-prevention trigger (`trg_item_categories_prevent_cycle`), and item-to-category assignments.
- **`ItemBarcode` (`item_barcodes`)**: Tenant-anchored barcode master with composite FK `(client_id, item_id)` -> `items(client_id, item_id)`, active `(client_id, normalized_barcode_value)` uniqueness, and single active primary barcode filtered unique index.
- **`PackagingUnit` (`packaging_units`)**: Item-specific packaging hierarchy (`Each`, `InnerPack`, `Case`, `Pallet`) with `UomCode` (`UomDefinition`), positive `ConversionQty` into `Item.BaseUomCode`, dimensions/weight, and active barcode uniqueness.
- **`InventoryLot` (`inventory_lots`) & `InventorySerial` (`inventory_serials`)**: Tenant-safe normalized lot and serial identifiers with QA lifecycle (`Released`, `Hold`, `Rejected`, `Quarantine`) and date-order check constraint.

```mermaid
erDiagram
    CLIENT ||--o{ ITEM : "owns"
    ITEM ||--o{ ITEM_BARCODE : "identifies (client_id, item_id)"
    ITEM ||--o{ PACKAGING_UNIT : "packages"
    ITEM ||--o{ ITEM_CATEGORY_MAPPING : "classified by"
    ITEM_CATEGORY ||--o{ ITEM_CATEGORY : "parent_category_id"
    ITEM_CATEGORY ||--o{ ITEM_CATEGORY_MAPPING : "groups"
    ITEM ||--o{ INVENTORY_LOT : "tracked by"
    INVENTORY_LOT ||--o{ INVENTORY_SERIAL : "contains"
```

---

## 2. API Contracts

### Item Master & Sub-Resources (`ItemsController` — `/api/v1/items`)
- `GET /api/v1/items` — Tenant-isolated paged list (`ClientId`, `Status`, `CategoryId`, `SearchTerm`).
- `GET /api/v1/items/{id}` — Detail with active barcodes, packaging units, and category IDs.
- `POST /api/v1/items` — Create item with normalized SKU, `Each` packaging unit, optional primary barcode, and reference master validation.
- `PUT /api/v1/items/{id}` — Update item (SKU immutable; tracking flags and `BaseUomCode` locked when stock/lots/serials/open commitments exist).
- `PATCH /api/v1/items/{id}/status` — Lifecycle status transition (`Active`, `Inactive`, `Discontinued`, `PendingReview`) with active dependency guards.
- `DELETE /api/v1/items/{id}` — Dependency-guarded soft delete.
- `GET /api/v1/items/lookup/barcode/{barcode}` — Tenant-safe barcode lookup across active `ItemBarcodes` and `PackagingUnits`.
- `GET/POST /api/v1/items/{itemId}/barcodes`, `PATCH .../barcodes/{barcodeId}/primary`, `DELETE .../barcodes/{barcodeId}` (deactivates without silent reassignment).
- `GET/POST/PUT/DELETE /api/v1/items/{itemId}/packaging-units` & `GET .../packaging-units/convert` (SKU-specific vs global physical `UomConversion`).
- `POST/DELETE /api/v1/items/{itemId}/categories/{categoryId}`.

### Product Categories (`ItemCategoriesController` — `/api/v1/item-categories`)
- `GET /api/v1/item-categories`, `GET /api/v1/item-categories/{id}`
- `POST /api/v1/item-categories`, `PUT /api/v1/item-categories/{id}`, `PATCH /api/v1/item-categories/{id}/status`, `DELETE /api/v1/item-categories/{id}` (`SuperAdmin`-only; cycle prevention + `AllocationPolicy`/child/mapping dependency guards).

### Lots & Serials (`InventoryLotsController` — `/api/v1/inventory-lots`, `/api/v1/inventory-serials`)
- `GET /api/v1/inventory-lots`, `GET /api/v1/inventory-lots/{id}`
- `PATCH /api/v1/inventory-lots/{id}/qa-status` (`Inbound.QualityInspect` or `Inventory.Adjust` Staff only)
- `GET /api/v1/inventory-serials` (tenant-safe read-only lookup).

---

## 3. RBAC, Lock Ordering & Operational Consumer Matrix

- **RBAC (`PartnerMasterAuthorization`):**
  - `UserType.Driver`: `403 Forbidden` across all catalog/lot/serial endpoints.
  - `UserType.Client`: Requires explicit DB-backed `items:*` / `inventory:view` permissions, verified `ClientId`, rejects `X-Tenant-Id` and `ClientId` overrides; `403` on platform `ItemCategory` mutations and `InventoryLot` QA mutations.
  - Facility-scoped `Staff`: Requires `ClientFacilityAccess` (`Active` required for mutations; `ClientId == null` list queries scoped to accessible clients).
- **Deterministic Lock Ordering:**
  - `ExecuteWithItemLifecycleLockAsync`: `CLIENT_LIFECYCLE:{clientId}` (shared) -> `ITEM_LIFECYCLE:{itemId}` (exclusive).
  - `ExecuteWithGlobalHierarchyLockAsync`: serializes platform `ItemCategory` mutations.
  - `ExecuteWithOperationalCommitmentLockAsync`: `CLIENT_LIFECYCLE` (shared) -> `FACILITY_LIFECYCLE` (shared) -> `CLIENT_FACILITY_ACCESS` (shared).
- **Operational Consumers Protected:**
  - `CreatePurchaseOrderCommand`, `CreateAsnCommand`, `CreateOutboundOrderCommand`, `ImportOutboundOrdersBulkCommand`, `ScanReceiptLineCommand`: Enforce `!IsDeleted && Status == ItemStatus.Active` and `PackagingUnit.ItemId` ownership.
  - `AllocationCandidateFilter`: Enforces `Item.Status == Active`, rejects unlotted stock when `IsLotTracked`, enforces `Lot.QaStatus == Released`, `!IsExpired`, and `MinShippingShelfLifeDays`.
  - `PickExecutionService` & `PackingExecutionService`: Match active `ItemBarcodes` and `PackagingUnits` barcodes; `PickExecutionService` re-verifies `Lot.QaStatus == Released && !Lot.IsExpired`.
  - `TransferInventoryCommand` & `ReserveInventoryCommand`: Enforce `Lot.QaStatus == Released` (plus `Item.Status == Active` and `ExecuteWithItemLifecycleLockAsync` on `ReserveInventoryCommand`).
- **MDM-1.5 Configuration Consistency:** `ConfigurationScopeMapper` maps `Item`, `ItemBarcode`, `PackagingUnit`, `ItemCategoryMapping` to `Client` scope epochs and `ItemCategory` to `Global` scope epochs.

---

## 4. Migration Strategy & Limitations

- Additive migration `20261129093458_MDM2_3_ItemCategoryPackagingAndTracking` runs fail-closed `DO $$` preflight collision detection across `items`, `item_barcodes`, `packaging_units`, `item_categories`, `inventory_lots`, and `inventory_serials`, deterministically backfills normalized columns and `item_barcodes.client_id`, creates composite tenant FKs and filtered unique indexes, and installs `trg_item_categories_prevent_cycle`.
- **Destructive Downgrade Limitation:** Executing `Down()` drops the newly added MDM-2.3 columns, normalized indexes, composite tenant FK on `item_barcodes`, and `trg_item_categories_prevent_cycle`. Take a full PostgreSQL backup prior to downgrading.
- **Serial Execution Limitation:** `InventorySerial` records are tenant-safe and queryable via `/api/v1/inventory-serials`, while full end-to-end serial scan/pick/pack/ship enforcement is not operationally wired in MDM-2.3 and is explicitly documented as a remaining limitation.
