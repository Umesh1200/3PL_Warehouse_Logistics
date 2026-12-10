# TD-01 — Handling-Unit Stock Integrity & MDM-5.2 Final Closure Report

**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Starting Baseline (MDM-5.2):** `1febdf95331d925c1bdb8ce73ea961abce53aee3` (docs `b217b4780e65a70612d2bb9f6cdffe7a8930ae63`)  
**TD-01 Implementation SHA:** `57ba9b3bdf0e9651de53fa4dc5bcf3c9f84ceb04`  
**GitHub Actions CI:** Workflow `#435`, Run [`48499887132`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48499887132), Attempt `1` — **3/3 jobs passed**  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  

---

## 1. Formal MDM-5.2 Final Closure Verification

Before initiating TD-01, the final MDM-5.2 closure gate was verified at the HTTP API layer (`IntegrationOutboxController.Replay` + database-authoritative `IntegrationHubAuthorization`), without modifying accepted MDM-5.2 production code.

### Verified HTTP API Scenarios

Covered by `Mdm52_FinalClosure_IntegrationOutboxController_InactiveConnectionReconciliationAndAuth` in [Mdm52ExternalConnectorsTests.cs](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Integrations/Mdm52ExternalConnectorsTests.cs):

| Check | Connection State | Caller / Action | Expected & Verified Result |
| :--- | :--- | :--- | :--- |
| 1 | `Suspended` | Authorized SuperAdmin / Staff submitting `ConfirmedAcceptedExternally` with structured reconciliation evidence | HTTP `200 OK`, event transitions to `Completed`, authoritative acknowledgement recorded, **0 outbound HTTP transmissions** |
| 2 | `Retired` | Authorized SuperAdmin / Staff submitting `ConfirmedNotAccepted` with structured reconciliation evidence | HTTP `200 OK`, event transitions to `Cancelled`, statutory reservation released for replacement-connection submission, connection remains `Retired`, **0 outbound HTTP transmissions** |
| 3 | `Suspended` / `Retired` | Unauthorized Staff (missing permission / cross-facility) and `Driver` principals | HTTP `403 Forbidden` (database-authoritative RBAC & active `ClientFacilityAccess`), event state untouched |
| 4 | `Suspended` / `Retired` | Ordinary replay (`ReconciliationDecision = None`) on inactive connection | Rejected (`InvalidDomainStateException` / HTTP `400`), inactive connection cannot transmit |

**Decision:** MDM-5.2 — External Integration Connectors is **formally closed** with zero blocking discrepancies.

---

## 2. Original TD-01 Defect and Business Impact

### Root Cause
In [StockOnHandConfiguration.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/StockOnHandConfiguration.cs), `stock_on_hand` previously enforced a 5-column unique index without `handling_unit_id` and without PostgreSQL `NULLS NOT DISTINCT`:

```sql
-- Previous defective index
CREATE UNIQUE INDEX ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot
    ON stock_on_hand (client_id, facility_id, item_id, location_id, lot_id);
```

This created two opposite data-integrity defects simultaneously:

1. **False uniqueness collision across distinct handling units (LPNs/totes/cartons):** Two physically separate handling units (`TOTE-A`, `TOTE-B`) carrying the same `(ClientId, FacilityId, ItemId, LotId)` staged or packed at the same `LocationId` (e.g., `PACK-01` or `STAGE-01`) violated the 5-tuple index, or caused loose-bin stock lookups to accidentally merge loose inventory into HU-bound stock.
2. **Duplicate `NULL` stock rows:** In PostgreSQL, standard `UNIQUE` indexes treat `NULL != NULL`. Because `lot_id` is nullable for non-lot-tracked SKUs (and `handling_unit_id` is nullable for loose bin stock), concurrent receiving, putaway, replenishment, transfer, or return transactions could insert **multiple duplicate `stock_on_hand` rows** for the exact same loose bin identity `(client_id, facility_id, item_id, location_id, NULL, NULL)`.

### Business Impact
- Multi-tote packing and multi-LPN staging at shared packing/staging locations could fail with `23505` unique-constraint errors.
- Loose inventory transfers/putaways could corrupt or commingle HU-allocated stock when `HandlingUnitId == null` was not filtered.
- Concurrent receiving or putaway into a non-lot-tracked loose bin could split on-hand inventory across duplicate rows, causing inaccurate available-to-promise (ATP) calculations, partial allocations, and cycle-count discrepancies.

---

## 3. Existing vs. Corrected Stock Identity

| Aspect | Pre-TD-01 Implementation | Post-TD-01 Implementation |
| :--- | :--- | :--- |
| **Unique Index Name** | `ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` | `uq_stock_on_hand_identity` |
| **Indexed Columns** | `(client_id, facility_id, item_id, location_id, lot_id)` | `(client_id, facility_id, item_id, location_id, lot_id, handling_unit_id)` |
| **PostgreSQL `NULL` Semantics** | Default (`NULLS DISTINCT`) — allowed duplicate `(..., NULL, NULL)` rows | PostgreSQL 16 `NULLS NOT DISTINCT` (`AreNullsDistinct(false)`) — strictly enforces single row for `NULL` lot and/or `NULL` HU |
| **Secondary Lookup Index** | None on `handling_unit_id` alone | `ix_stock_on_hand_handling_unit_id` on `(handling_unit_id)` |
| **Distinct HUs at Same Location + Lot** | Blocked (`23505`) | Permitted (`hu1`, `hu2`, and loose `NULL` coexist cleanly) |
| **Loose vs. HU Operational Filtering** | Operational loose-bin commands omitted `HandlingUnitId == null` | Receiving, Putaway, Cross-Dock, Transfers, Replenishment, and Returns explicitly scope loose stock to `HandlingUnitId == null` |
| **Movable HU Consolidation (Pick/Pack)** | Location-coupled lookup could fragment movable tote balances | `PickExecutionService` and `PackingExecutionService` key movable `HandlingUnit` balances by `(ClientId, FacilityId, ItemId, LotId, HandlingUnitId)` so a pick tote (`CurrentLocationId == null`) retains a single consolidated balance across multi-bin picks |
| **Concurrent Upsert Serialization** | Unsynchronized check-then-insert on new stock rows | Deterministic PostgreSQL transactional advisory lock (`pg_advisory_xact_lock`) via `StockOnHand.BuildIdentityLockKey(...)` + `ExecuteWithNamedAdvisoryLockAsync` |

---

## 4. Stock Identity & Concurrency Diagrams

### 4.1 Stock Identity Model

```mermaid
erDiagram
    CLIENT ||--o{ STOCK_ON_HAND : "client_id (tenant)"
    FACILITY ||--o{ STOCK_ON_HAND : "facility_id"
    ITEM ||--o{ STOCK_ON_HAND : "item_id"
    LOCATION ||--o{ STOCK_ON_HAND : "location_id"
    INVENTORY_LOT |o--o{ STOCK_ON_HAND : "lot_id (nullable)"
    HANDLING_UNIT |o--o{ STOCK_ON_HAND : "handling_unit_id (nullable)"

    STOCK_ON_HAND {
        uuid stock_id PK
        uuid client_id "UK1 (NULLS NOT DISTINCT)"
        uuid facility_id "UK1 (NULLS NOT DISTINCT)"
        uuid item_id "UK1 (NULLS NOT DISTINCT)"
        uuid location_id "UK1 (NULLS NOT DISTINCT)"
        uuid lot_id "UK1 nullable (NULLS NOT DISTINCT)"
        uuid handling_unit_id "UK1 nullable (NULLS NOT DISTINCT)"
        decimal qty_available
        decimal qty_allocated
        decimal qty_reserved
        int version "Optimistic concurrency token"
    }
```

### 4.2 Loose Bin vs. Handling-Unit Stock Identity Rules

```mermaid
flowchart TD
    A["Stock Upsert Request"] --> B{"HandlingUnitId present?"}
    B -- "No (Loose Bin Stock)" --> C["Identity: (Client, Facility, Item, Location, Lot?, NULL)"]
    C --> D["Acquire Advisory Lock: BuildIdentityLockKey(Client, Facility, Item, Location, Lot?, NULL)"]
    D --> E["Query WHERE HandlingUnitId == NULL"]
    E --> F["Upsert Single Loose Row (Enforced by uq_stock_on_hand_identity NULLS NOT DISTINCT)"]

    B -- "Yes (HU / Tote / Carton)" --> G{"Movable HU in Pick/Pack?"}
    G -- "Yes" --> H["Lock Key: BuildIdentityLockKey(Client, Facility, Item, Guid.Empty, Lot?, HandlingUnitId)"]
    H --> I["Query by (Client, Facility, Item, Lot?, HandlingUnitId)"]
    I --> J["Maintain Single Consolidated HU Balance Across Multi-Bin Picks"]
    G -- "No (Location-Bound HU)" --> K["Lock Key: BuildIdentityLockKey(Client, Facility, Item, Location, Lot?, HandlingUnitId)"]
    K --> L["Query by Exact 6-Tuple"]
    L --> M["Upsert HU Row (Coexists with Other HUs & Loose Stock at Same Location)"]
```

### 4.3 Concurrent Loose-Bin Creation Serialization

```mermaid
sequenceDiagram
    participant T1 as Transaction 1 (DbContext A)
    participant PG as PostgreSQL 16
    participant T2 as Transaction 2 (DbContext B)

    par Concurrent Arrival for (Client, Facility, Item, Location, NULL, NULL)
        T1->>PG: BEGIN + pg_advisory_xact_lock(hashtextextended(lockKey, 0))
        T2->>PG: BEGIN + pg_advisory_xact_lock(hashtextextended(lockKey, 0))
    end
    Note over PG,T2: T2 blocks on advisory lock until T1 commits
    T1->>PG: SELECT stock_on_hand WHERE ... AND lot_id IS NULL AND handling_unit_id IS NULL
    PG-->>T1: 0 rows
    T1->>PG: INSERT stock_on_hand (qty_available = 10)
    T1->>PG: COMMIT (releases advisory lock)
    PG-->>T2: Advisory lock acquired
    T2->>PG: SELECT stock_on_hand WHERE ... AND lot_id IS NULL AND handling_unit_id IS NULL
    PG-->>T2: 1 row (qty_available = 10)
    T2->>PG: UPDATE stock_on_hand SET qty_available = 25, version = version + 1
    T2->>PG: COMMIT
    Note over PG: Result: Exactly 1 row, QtyAvailable = 25, zero 23505 failures
```

---

## 5. Database Schema & Non-Destructive Migration Safety Analysis

**Migration:** [20261210071554_TD01_StockOnHandHandlingUnitUniqueness.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261210071554_TD01_StockOnHandHandlingUnitUniqueness.cs)

### Schema Changes
1. Drops legacy 5-tuple index `ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot`.
2. Creates non-unique lookup index `ix_stock_on_hand_handling_unit_id` on `stock_on_hand (handling_unit_id)`.
3. Creates `uq_stock_on_hand_identity` on `stock_on_hand (client_id, facility_id, item_id, location_id, lot_id, handling_unit_id)` with `Npgsql:NullsDistinct = false` (PostgreSQL 16 `NULLS NOT DISTINCT`).

### Migration & Rollback Safety (`Up()` and `Down()`)
- **Zero silent deletion or automatic merging:** Neither `Up()` nor `Down()` deletes, merges, or mutates inventory quantities.
- **Forward pre-flight (`Up()`):** Executes a `DO $$ ... $$` guard grouping by `(client_id, facility_id, item_id, location_id, COALESCE(lot_id, '00000000-...'), COALESCE(handling_unit_id, '00000000-...')) HAVING COUNT(*) > 1`. If any pre-existing duplicate rows exist (including legacy duplicate `NULL` rows), the migration aborts with an actionable `TD-01 migration aborted` exception listing the exact duplicate group count, leaving all inventory rows intact for controlled operational reconciliation.
- **Rollback pre-flight (`Down()`):** Executes a `DO $$ ... $$` guard checking whether multiple handling units share the same 5-tuple `(client_id, facility_id, item_id, location_id, lot_id)` before re-creating the legacy 5-tuple unique index. If rollback would violate the narrower 5-tuple constraint, `Down()` aborts cleanly without destroying HU stock.

---

## 6. Operational Consumer Inventory

| Operational Flow | File | TD-01 Enhancement |
| :--- | :--- | :--- |
| **Domain Lock Key** | [StockOnHand.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Inventory/StockOnHand.cs) | Added `StockOnHand.BuildIdentityLockKey(clientId, facilityId, itemId, locationId, lotId, handlingUnitId)` |
| **Receiving Completion** | [CompleteReceivingSessionCommand.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/Inbound/Commands/CompleteReceivingSessionCommand.cs) | Filtered loose receiving upsert by `HandlingUnitId == null` and serialized under `BuildIdentityLockKey` |
| **Putaway (Direct & Task)** | [ConfirmPutawayCommand.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/Inventory/Commands/ConfirmPutaway/ConfirmPutawayCommand.cs), [ConfirmPutawayTaskCommand.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/Inbound/Commands/ConfirmPutawayTaskCommand.cs) | Scoped source & destination loose stock to `HandlingUnitId == null` and serialized destination upsert under `BuildIdentityLockKey` |
| **Cross-Dock Confirmation** | [ConfirmCrossDockTaskCommand.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/CrossDock/Commands/ConfirmCrossDockTaskCommand.cs) | Scoped cross-dock staging stock to `HandlingUnitId == null` and serialized under `BuildIdentityLockKey` |
| **Inventory Transfers** | [TransferInventoryCommand.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/Inventory/Commands/TransferInventory/TransferInventoryCommand.cs) | Scoped loose transfers to `HandlingUnitId == null` so loose transfers never merge into HU-bound stock at the same location; serialized destination upsert |
| **Replenishment** | [ReplenishmentService.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Inventory/ReplenishmentService.cs) | Scoped replenishment destination bin lookup to `HandlingUnitId == null` and serialized under `BuildIdentityLockKey` |
| **Returns Receiving** | [ReturnReceivingService.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/ReturnReceivingService.cs) | Scoped return restock lookup to `LotId == null && HandlingUnitId == null` and serialized under `BuildIdentityLockKey` |
| **Picking Execution** | [PickExecutionService.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Picking/PickExecutionService.cs) | Keyed movable pick tote (`HandlingUnitId`) upsert by `(ClientId, FacilityId, ItemId, LotId, HandlingUnitId)` with `Guid.Empty` location lock key |
| **Packing Execution** | [PackingExecutionService.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Packing/PackingExecutionService.cs) | Keyed target carton (`HandlingUnitId`) upsert consistently under `(ClientId, FacilityId, ItemId, LotId, HandlingUnitId)` lock key |

---

## 7. PostgreSQL `PG-133` Verification Evidence

Implemented in [Td01PostgresCheck.cs](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Td01PostgresCheck.cs) and executed against real PostgreSQL 16 in GitHub Actions `rollback-retry` (`148991273547`):

1. **Coexistence of distinct HUs + loose stock:** Inserted `hu1` (`TOTE-TD1-A`), `hu2` (`TOTE-TD1-B`), and loose stock (`HandlingUnitId = NULL`) for the exact same `(Client1, Facility, Item1, Location, Lot)` plus `Client2` stock at the same location — all 4 rows persisted cleanly.
2. **Duplicate HandlingUnit rejection:** Inserting a duplicate row with the same `(Client1, Facility, Item1, Location, Lot, hu1)` failed with PostgreSQL `SqlState = 23505` on `uq_stock_on_hand_identity`.
3. **NULLS NOT DISTINCT enforcement:** Inserting a duplicate row with `(Client2, Facility, Item2, Location, LotId = NULL, HandlingUnitId = NULL)` failed with PostgreSQL `SqlState = 23505` on `uq_stock_on_hand_identity`.
4. **Concurrent loose-bin creation:** Two independent PostgreSQL `DbContext` scopes synchronized via `TaskCompletionSource` raced to upsert loose stock (`+10` and `+15`) under `StockOnHand.BuildIdentityLockKey` — converged to **1 row** with exact conserved `QtyAvailable = 25`.
5. **Non-destructive migration pre-flight:** Migrated an isolated database to the pre-TD-01 migration, seeded two duplicate `(LotId = NULL, HandlingUnitId = NULL)` rows permitted by the old schema, and ran `MigrateAsync()`. Confirmed the migration aborted cleanly with `TD-01 migration aborted` and preserved **both** rows (`Count == 2`, zero rows deleted or merged).

---

## 8. Regression Matrix & Verification Evidence

### Automated Verification Summary

| Suite | Result | Exact Count / Scope | Execution Environment |
| :--- | :--- | :--- | :--- |
| **.NET Unit & Security Regression Tests** | **Passed** | **1,617 / 1,617** (0 failed, 0 skipped; +1 MDM-5.2 closure HTTP test, +2 TD-01 unit tests) | Local + GitHub Actions Job [`148991273596`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48499887132/job/148991273596) |
| **PostgreSQL 16 Verification (`rollback-retry`)** | **Passed** | **PG-1 through PG-133** (all prior inventory, picking, packing, shipping, cycle-count, MDM-1..MDM-5.2, and new TD-01 `PG-133` checks) | GitHub Actions Job [`148991273547`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48499887132/job/148991273547) |
| **Live Backend Playwright E2E** | **Passed** | **11 / 11** live operational scenarios (PostgreSQL 16 + Redis 7) | GitHub Actions Job [`148991273328`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48499887132/job/148991273328) |
| **Frontend Vitest Suite** | **Passed** | **18 / 18** test files, **139 / 139** tests | Local |
| **Frontend Production Build** | **Passed** | `tsc --noEmit && vite build` (0 errors) | Local |

### Functional Coverage Matrix

| Requirement | Verification Coverage | Status |
| :--- | :--- | :--- |
| Separate stock records for distinct HUs | `PG-133` Step 1 (`hu1`, `hu2`, `NULL` coexist) + `Td01HandlingUnitStockIntegrityTests` | Verified |
| Duplicate prevention within authoritative identity | `PG-133` Step 2 (`23505` on duplicate HU) | Verified |
| Null handling-unit & null lot uniqueness | `PG-133` Step 3 (`23505` via `NULLS NOT DISTINCT`) | Verified |
| Concurrent stock creation & updates | `PG-133` Step 4 (2 independent PostgreSQL sessions under `BuildIdentityLockKey`) | Verified |
| Receiving & putaway | Existing `PG-*` receiving/putaway checks + `CompleteReceivingSessionCommand`, `ConfirmPutawayCommand`, `ConfirmPutawayTaskCommand` | Verified |
| Transfers & replenishment | `Td01HandlingUnitStockIntegrityTests` (loose transfer isolation from HU stock) + `TransferInventoryCommand`, `ReplenishmentService` | Verified |
| Picking, packing & shipment | Existing `PG-*` (`P74-0B-05` multi-bin tote consolidation, packing, shipping) + Live Playwright `11/11` | Verified |
| Stock adjustments & cycle counting | Existing `.NET` cycle count & inventory adjustment tests (`1,617/1,617`) + `PG-*` | Verified |
| Migration application & rollback safety | `PG-133` Step 5 (non-destructive `Up()` abort preserving rows) + `Down()` 5-tuple collision guard | Verified |
| Tenant, client & facility isolation | `PG-133` Steps 1 & 4 (multi-client isolation + `ITenantProvider` scoping) + `BuildIdentityLockKey` tests | Verified |

---

## 9. Changed-File Inventory

18 files changed between `b217b4780e65a70612d2bb9f6cdffe7a8930ae63` and `57ba9b3bdf0e9651de53fa4dc5bcf3c9f84ceb04`:

- **Domain:**
  - `src/Core/Warehouse3PL.Domain/Entities/Inventory/StockOnHand.cs`
- **Application Commands:**
  - `src/Core/Warehouse3PL.Application/Features/CrossDock/Commands/ConfirmCrossDockTaskCommand.cs`
  - `src/Core/Warehouse3PL.Application/Features/Inbound/Commands/CompleteReceivingSessionCommand.cs`
  - `src/Core/Warehouse3PL.Application/Features/Inbound/Commands/ConfirmPutawayTaskCommand.cs`
  - `src/Core/Warehouse3PL.Application/Features/Inventory/Commands/ConfirmPutaway/ConfirmPutawayCommand.cs`
  - `src/Core/Warehouse3PL.Application/Features/Inventory/Commands/TransferInventory/TransferInventoryCommand.cs`
- **Infrastructure Persistence & Migrations (1 TD-01 migration only):**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/StockOnHandConfiguration.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261210071554_TD01_StockOnHandHandlingUnitUniqueness.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261210071554_TD01_StockOnHandHandlingUnitUniqueness.Designer.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/ApplicationDbContextModelSnapshot.cs`
- **Infrastructure Services:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Inventory/ReplenishmentService.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Packing/PackingExecutionService.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Picking/PickExecutionService.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/ReturnReceivingService.cs`
- **Tests & PostgreSQL Verification:**
  - `tests/Warehouse3PL.UnitTests/Integrations/Mdm52ExternalConnectorsTests.cs`
  - `tests/Warehouse3PL.UnitTests/Inventory/Td01HandlingUnitStockIntegrityTests.cs`
  - `tests/verification/Phase73PostgresCheck/Program.cs`
  - `tests/verification/Phase73PostgresCheck/Td01PostgresCheck.cs`

---

## 10. Preservation & Stop Gate Confirmation

- `main` and `origin/main` remain preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- User-owned untracked artifacts (`docs/Phase6_7_8_Discovery.md` and `mapnav/`) are untouched.
- All accepted MDM-1 through MDM-5.2 functionality, MDM-5.1 lease fencing / credential vault / replay ledger, MDM-5.2 statutory reservation & reconciliation safeguards, and disabled-by-default D2/D5 production gates are preserved.
- Stopped at the **TD-01 independent acceptance gate**; `MDM-6` and `Phase 8` have not been initiated.
