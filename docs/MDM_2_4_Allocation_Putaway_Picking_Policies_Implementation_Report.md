# MDM-2.4 — Allocation, Putaway & Picking Policies Implementation Report

**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Baseline:** `5f0f9102655a78013b6d1382bb97aa2b1b6e4def` (MDM-2.3)

---

## 1. Summary of Implemented Changes

### A. Policy Ownership & Scope (`MDM04-R05` / `MDM24-D01`)
- Added `IOptionalTenantEntity` (`Guid? ClientId`) and `PolicyScope` (`FacilityDefault`, `ClientOverride`) in Domain.
- Extended `AllocationPolicy`, `PutawayStrategyRule`, `SlottingPolicy`, and `ProductAffinityPolicy` to implement `IOptionalTenantEntity` and `PolicyScope`, and created `PickingPolicy` (`src/Core/Warehouse3PL.Domain/Entities/Outbound/PickingPolicy.cs`).
- Added `IsHazmatApproved` and `AllowedHazardClassesCsv` to `WarehouseZone` and `LocationStorageProfile`.
- Updated `ApplicationDbContext` with `IOptionalTenantEntity` global query filter (`BypassTenantFilter || e.ClientId == null || e.ClientId == CurrentTenantId`), `NormalizePolicyEntities()`, and `DbSet<PickingPolicy>`.
- Registered all 5 policy entities in `ConfigurationScopeMapper` for atomic scope epoch and outbox tracking.

### B. Unified Operational Safety Floor (`MDM24-D02`)
- Implemented `IOperationalSafetyFloorValidator` / `OperationalSafetyFloorValidator` unifying thermal bands (`Frozen <= -18°C`, `Refrigerated 2°C..8°C`, `TemperatureControlled 15°C..25°C`, `Ambient`) and fail-closed hazmat compatibility (`IsHazmatApproved`, `AllowedHazardClassesCsv`).
- Refactored `PutawaySafetyValidator`, `AllocationCandidateFilter` (eliminating `-15m` vs `-18m` discrepancy), and `SlottingOptimizationService` to delegate to `OperationalSafetyFloorValidator`.

### C. Policy Resolution, Management APIs & `AllowMixedLots`
- Implemented `PolicyMasterAuthorization` and `IPolicyMasterService` / `PolicyMasterService` with deterministic precedence (`ClientOverride + Category > ClientOverride > FacilityDefault + Category > FacilityDefault`, `Priority`, effective dates) and DB-authoritative authorization (`FacilityDefault` restricted to authorized Staff; `ClientOverride` allowed for owning Client or authorized Staff; Driver rejected).
- Added `AllocationPoliciesController`, `PickingPoliciesController`, `ProductAffinityPoliciesController`, and extended `PutawayStrategyController` and `SlottingOptimizationController`.
- Fixed `AllocationPolicy.AllowMixedLots == false` enforcement across existing active line allocations and multi-bin/fallback planning in `AllocationEngine` and `AllocationExecutionService`.

### D. `ClientOperationalPreference` Consumers & `MDM23-N01` Carry-Forward
- Implemented `ClientOperationalPreferenceResolver` and wired all 7 fields into `StartReceivingSessionCommand`, `ScanReceiptLineCommand`, `CompleteReceivingSessionCommand`, `CreateOutboundOrderCommand`, `ImportOutboundOrdersBulkCommand`, `ShipmentConsolidationService`, `ReturnReceivingService`, and `PutawaySafetyValidator`.
- Fixed `MDM23-N01`:
  - `ConfirmPutawayTaskCommand` and `ConfirmPutawayCommand`: acquire `AcquireSharedItemLifecycleLocksAsync` and reload `Item`/`Lot` under lock.
  - `PickExecutionService.ConfirmPickAsync` & `ReportShortPickAsync`: acquire `AcquireSharedItemLifecycleLocksAsync`, reload `Item` (with `Barcodes`/`PackagingUnits`) and `Lot` under lock, enforce `PickingPolicy` short-pick rules, and restore `StockOnHand` via `RestoreAllocatedQuantity`.
  - `PackingExecutionService.PackItemAsync`: reload `Item` (`Barcodes`/`PackagingUnits`) under lock and reject inactive/deleted items.
  - `AllocationExecutionService.ExecuteOrderDeallocationAsync` & `ReleaseAllocationAsync`: acquire `AcquireStockAllocationLocksAsync` and reload `StockOnHand`/`Lot` under lock.
  - `CancelOutboundOrderCommand`: transactional cancellation under item + stock locks releasing active `InventoryAllocations` and restoring `StockOnHand`.

### E. Additive Migration
- Generated and hardened `20261130092442_MDM2_4_AllocationPutawayMdm04R05AndPickingPolicies`:
  - Fail-closed `DO $$` preflight check for duplicate active `allocation_policies`.
  - Preserves existing client-owned rows as `PolicyScope = 'ClientOverride'`.
  - Creates `NULLS NOT DISTINCT` unique indexes (`ux_allocation_policies_scope_active`, `ux_picking_policies_scope_active`) and scope/date `CHECK` constraints.

---

## 2. Verification Results

- **`.NET` Unit & Integration Tests (`dotnet test --no-restore`):** `1,504 / 1,504` passed (`0` failed, `0` skipped), including `Mdm24PoliciesAndSafetyFloorTests` and `Mdm04OperationsPolicyWiringTests`.
- **Frontend (`tsc --noEmit`, `vite build`, `vitest run`):** `tsc` clean, Vite build succeeded, `111 / 111` Vitest tests passed (`13 / 13` files).
- **Live PostgreSQL 16 (`Mdm24PostgresCheck.cs`, `PG-83`–`PG-90`):** Executed in GitHub Actions CI against PostgreSQL 16 + Redis 7. See `docs/MDM_2_4_Acceptance_Remediation_Report.md` for full R01–R04 closure evidence.
