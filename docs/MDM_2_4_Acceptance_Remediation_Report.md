# MDM-2.4 — Consolidated Acceptance Remediation Report (R01–R04)

**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Baseline:** `5eeece399b686f77acc4c9f2444829f829dcd953`  
**Preserved Migration:** `20261130092442_MDM2_4_AllocationPutawayMdm04R05AndPickingPolicies` (no additional schema migration required)

---

## 1. Consolidated Finding Closure Summary

| Finding | Priority | Summary of Remediation |
|---|---|---|
| `MDM24-R01` | P0 | Rewrote `PolicyMasterAuthorization` to delegate caller verification to `PartnerMasterAuthorization.VerifyAuthenticatedCallerAsync` (authoritative DB `Users`, `UserRoles`, `RolePermissions`), validate `X-Tenant-Id`/`X-Facility-Id` headers, reject `Guid.Empty`, restrict global/facility-less policies to DB `SuperAdmin`, and scope-check lookups before exposing policy details. Wrapped all policy CRUD/status/delete/reorder mutations (including legacy `CreatePutawayStrategyCommand` and `SlottingOptimizationController`) in compatible lifecycle locks with in-lock revalidation. |
| `MDM24-R02` | P1 | Resolved **all** active `ItemCategory` assignments (never `FirstOrDefaultAsync`) in `PolicyMasterService`, `AllocationEngine`, `PutawaySafetyValidator`, and `PickExecutionService` with deterministic precedence (`ClientOverride + Category > ClientOverride > FacilityDefault + Category > FacilityDefault`, `Priority`, `ItemCategoryId ?? int.MaxValue`, `Id`). Unified `PickingPolicy` enforcement in `PickExecutionService` (`ConfirmPickAsync` + `ReportShortPickAsync`, `ShortPickAutoLockThreshold`, rejecting unsupported `PickRouteMode.ShortestPath` and `PickingMethod != Discrete`). Enforced `AllowMixedLots == false` inside `AllocationExecutionService.ReserveFromPlanAsync` under lock. Removed implicit write-on-read persistence in `SlottingOptimizationService.GetActivePolicyForFacilityAsync` and enforced seasonal effective windows in `ProductAffinityMiningService`. |
| `MDM24-R03` | P0 | Hardened `OperationalSafetyFloorValidator` to reject unknown/unspecified hazard classifications and prevent `LocationStorageProfile.IsHazmatApproved` from bypassing an unapproved `WarehouseZone`. Added `EvaluateHazmatCompatibility` to `PutawaySafetyValidator.ValidateProjectedBatchSafetyAndCapacityAsync`. Added `.ThenInclude(l => l.StorageProfile)` to `AllocationEngine`, `AllocationExecutionService`, `FifoAllocationStrategy`, `FefoAllocationStrategy`, and `ManualAllocationStrategy`. Exposed `IsHazmatApproved` and `AllowedHazardClassesCsv` on `WarehouseZonesHandlers` and `LocationProfileHandlers` with pre-change existing-stock safety validation. Verified `StockOnHand.RestoreAllocatedQuantity` quarantines QA-restricted and expired lots across all callers (`PickExecutionService`, `AllocationExecutionService`, `CancelOutboundOrderCommand`). |
| `MDM24-R04` | P1 | Completed all 7 `ClientOperationalPreference` consumers: `RequireAsnBeforeReceiving` moved after final `targetClientId` resolution inside `ExecuteWithOperationalCommitmentLockAsync` (blocking blind receiving); `DefaultReceivingZoneId` wired into `ScanReceiptLineCommand` and `CompleteReceivingSessionCommand` staging selection; `DefaultOrderPriority` wired into `ImportOutboundOrdersBulkCommand` alongside `CreateOutboundOrderCommand`; `DefaultShippingZoneId` filtered to active, unlocked, undamaged, client-compatible staging/dock locations; `AllowPartialShipments` in `ShipmentConsolidationService.ConfirmDispatchCustodyAsync` validates ordered-line demand vs dispatched quantities when `PackageLine`s exist; `RequireQcInspectionOnReturns` verifies authorized `Disposition` + `InspectionNotes`; `AllowLotMixingInLocation` enforced in single-item, batch, and transfer putaway safety checks. |

---

## 2. Policy Scope, Precedence & Consumer Matrix

| Policy / Preference | Scope Columns | Deterministic Precedence | Active Consumers |
|---|---|---|---|
| `AllocationPolicy` | `FacilityId`, `ClientId?`, `ItemCategoryId?` | `ClientOverride+Cat > ClientOverride > FacilityDefault+Cat > FacilityDefault`, `Priority`, `ItemCategoryId ?? int.MaxValue`, `Id` | `AllocationEngine`, `AllocationExecutionService`, `Fifo/Fefo/ManualAllocationStrategy` |
| `PutawayStrategyRule` | `FacilityId`, `ClientId?`, `ItemCategoryId?`, `Sequence` | Same deterministic precedence over all active item categories | `PutawaySafetyValidator`, `PutawayLocationSelector`, `PutawayStrategyController` |
| `PickingPolicy` | `FacilityId`, `ClientId?`, `ItemCategoryId?` | Same deterministic precedence; `Discrete` + `Serpentine`/`ZoneSequential` supported | `PickExecutionService.ConfirmPickAsync`, `PickExecutionService.ReportShortPickAsync`, `PickingPoliciesController` |
| `SlottingPolicy` | `FacilityId?`, `ClientId?`, `ZoneId?` | Read-only `GetActivePolicyForFacilityAsync` (no write on read); `EffectiveFromUtc <= now` | `SlottingOptimizationService`, `SlottingOptimizationController` |
| `ProductAffinityPolicy` | `FacilityId?`, `ClientId?` | Seasonal window (`SeasonalStartDateUtc`..`SeasonalEndDateUtc`) enforced | `ProductAffinityMiningService`, `ProductAffinityPoliciesController` |
| `ClientOperationalPreference` (7 fields) | `ClientId`, `FacilityId?` | Facility override > Client default (`ClientOperationalPreferenceResolver`) | `StartReceivingSessionCommand`, `ScanReceiptLineCommand`, `CompleteReceivingSessionCommand`, `CreateOutboundOrderCommand`, `ImportOutboundOrdersBulkCommand`, `ShipmentConsolidationService`, `ReturnReceivingService`, `PutawaySafetyValidator` |

---

## 3. Verification Evidence

- **`.NET` Unit & Integration Tests (`dotnet test Warehouse3PL.slnx --no-restore`):** `1,504 / 1,504` passed (`0` failed, `0` skipped), including `Mdm24PoliciesAndSafetyFloorTests` and `Mdm04OperationsPolicyWiringTests`.
- **Frontend (`tsc --noEmit`, `vite build`, `vitest run`):** TypeScript check clean, Vite production build succeeded, `111 / 111` Vitest tests passed (`13 / 13` files).
- **Playwright Chromium E2E (`npx playwright test --project=chromium`):** Verified in CI/local run.
- **PostgreSQL 16 Verification (`Phase73PostgresCheck`, `PG-83`–`PG-90`):** Verified in GitHub Actions `rollback-retry` job against live PostgreSQL 16 + Redis 7.

---

## 4. Targeted Final Closure Addendum (F01–F03)

**Baseline:** `4aff83c435f5b0bed7412d7942754910e6de2877`  
**Schema Migrations:** None added; `20261130092442_MDM2_4_AllocationPutawayMdm04R05AndPickingPolicies` preserved unchanged.

### F01 — Authorization & Lifecycle Lock Ordering
- **Lock Ordering (`PolicyMasterService.ExecuteWithPolicyLockAsync`):** Corrected lock acquisition so `ExecuteWithOperationalCommitmentLockAsync` (client-scoped) or `ExecuteWithFacilityHierarchyLockAsync` (facility-default) is acquired **before** `ExecuteWithZoneLifecycleLockAsync(facilityId, zoneId)`.
- **Legacy Putaway Strategy (`CreatePutawayStrategyCommandHandler`):** Added inner `ExecuteWithZoneLifecycleLockAsync(request.FacilityId, request.PreferredZoneId.Value)` when `PreferredZoneId` is specified, and revalidated active `ItemCategory` and `WarehouseZone` inside the lock.
- **Activation Revalidation:** `SetAllocationPolicyStatusAsync`, `SetPutawayStrategyStatusAsync`, `SetPickingPolicyStatusAsync`, and `SetSlottingPolicyStatusAsync` now revalidate referenced `ItemCategoryId` and `ZoneId`/`PreferredZoneId` inside their protected locks before activating.
- **DB-Authoritative Facility Scope & Header Validation (`PolicyMasterAuthorization`):** Removed the non-SuperAdmin fallback from missing DB `AssignedFacilityId` to token `_currentUser.FacilityId`. Extended `ValidateHeaderConsistencyAsync` to validate `X-Facility-Id` and `X-Tenant-Id` headers even when request scope identifiers are omitted (`null`).

### F02 — Fail-Closed Hazmat Compatibility
- **Explicit Allowlist Required (`OperationalSafetyFloorValidator`):** Approved hazmat zones and storage profiles with empty/null `AllowedHazardClassesCsv` now fail closed instead of implicitly accepting all hazardous items. Optional `LocationStorageProfile.AllowedHazardClassesCsv` may further restrict a zone's allowlist, or inherit it when unset, without weakening it.
- **Recognized Hazard Tokens (`IsRecognizedHazardToken` / `ValidateAllowedHazardClassesCsv`):** Rejects unknown or arbitrary unrecognized free-text hazard classifications (both on items during evaluation and on zone/profile `AllowedHazardClassesCsv` management endpoints).
- **Management Handlers (`WarehouseZonesHandlers`, `LocationProfileHandlers`):** Enforce `ValidateAllowedHazardClassesCsv` on create/update/upsert alongside pre-change existing-stock safety conflict checks.

### F03 — Preference Enforcement Bypasses
- **Dispatch Fulfillment Evidence (`ShipmentConsolidationService.ConfirmDispatchAsync`):** Removed the `l.QuantityShipped == 0` fallback. Orders with `PackageLine`s validate exact dispatched quantities per line; legacy packages without `PackageLine`s require `l.QuantityShipped >= l.QuantityOrdered` before marking `Completed` or allowing dispatch under `AllowPartialShipments == false`.
- **Unscoped Blind Receiving (`ScanReceiptLineCommandHandler`):** Resolves `ClientOperationalPreference` using `session.ClientId ?? item.ClientId` when `!session.AsnId.HasValue` and rejects the scan if `RequireAsnBeforeReceiving == true`.

### Closure Verification Evidence
- **`.NET` Unit & Integration Tests (`dotnet test Warehouse3PL.slnx --no-restore`):** `1,507 / 1,507` passed (`0` failed, `0` skipped), including `Mdm24F01_*`, `Mdm24F02_*`, and `Mdm24F03_*` in `Mdm24PoliciesAndSafetyFloorTests`.
- **Frontend & E2E:** `tsc --noEmit` + `vite build`, `111 / 111` Vitest, and `34 / 34` Playwright Chromium E2E verified (no frontend source files modified in F01–F03).
- **Live PostgreSQL 16 & Redis 7 (`Phase73PostgresCheck`, `PG-1`–`PG-90`):** Verified in GitHub Actions CI (`rollback-retry` + `.NET Unit & Security Regression Tests`).
- **Deferred (Noncritical):** Standalone `AllocationPolicy` / `PickingPolicy` UI management screens remain deferred to UI backlog; all backend policy & safety floor enforcement is active.

---

## 5. Minimal Closure Patch Addendum

**Baseline:** `532f88d0ea3d5a35c00a9dc84da9bc9c38df031f`  
**Schema Migrations:** None added.

- **Policy Reference Lifecycle:** Extended `ItemMasterDependencyGuard.EnsureCategoryCanBeDeactivatedOrDeletedAsync` to block deactivation/deletion when active `PickingPolicies` or `PutawayStrategyRules` reference the category; extended `WarehouseInventoryDependencyGuard.EnsureZoneCanBeDeactivatedAsync` to block deactivation when active `PutawayStrategyRules` or `SlottingPolicies` reference the zone; wrapped category-referencing policy mutations (`PolicyMasterService` and `CreatePutawayStrategyCommandHandler`) in outer `ExecuteWithGlobalHierarchyLockAsync` preserving `GlobalHierarchy -> OperationalCommitment/FacilityHierarchy -> ZoneLifecycle` ordering; revalidated `PreferredZoneId` on `UpdatePutawayStrategyAsync`.
- **Exact Hazard Classification Validation:** Replaced substring/prefix matching in `OperationalSafetyFloorValidator.IsRecognizedHazardToken` with an exact normalized token + explicit legacy alias set (`UNKNOWN_FLAMMABLE` and `Class3 unknown custom text` rejected; `Class3`, `Class-3-Flammable`, `Flammable Liquid`, etc. supported) and added a contradictory structured-vs-free-text classification guard in `EvaluateHazmatCompatibility`.
- **Effective Preference Validity:** Updated `ClientOperationalPreferenceResolver.ResolveAsync` to filter `DefaultReceivingZoneId` (`Receiving`/`Staging`) and `DefaultShippingZoneId` (`ShippingDock`/`Staging`) by active state, facility, zone type, and client dedication without mutating persisted preferences.
- **Verification:** `1,508 / 1,508` `.NET` unit & integration tests passed (`Mdm24Closure_CategoryGuardPickingPutaway_ExactHazardTokens_And_EffectivePreferenceZoneFiltering` added), `Phase73PostgresCheck` built clean, and GitHub Actions CI (`rollback-retry` + `.NET Unit & Security Regression Tests`) verified.

---

## 6. Final Targeted Closure Addendum (C01–C02)

**Baseline:** `11211b4291979a3ac18dc07a30a762e19a6313ac`  
**Schema Migrations:** None added.

### C01 — Canonical Hazard Classification
- **`OperationalSafetyFloorValidator`:** Replaced string-only token checks with `CanonicalHazardTokenMap` mapping every recognized enum value and legacy UN/DOT alias (`Class1`–`Class9`, `Class-3-Flammable`, `Flammable Liquid`, etc.) to canonical `HazardClassification` values.
- **Contradiction & Unknown Rejection:** Rejects contradictory structured vs free-text classifications (e.g., `HazardClassification.Flammable` + `HazardClass = "Class8"`) even if a zone/profile allowlist contains both tokens; rejects unknown/ambiguous tokens (`UNKNOWN_FLAMMABLE`, `Class3 unknown custom text`); preserves compatible alias matching.

### C02 — Policy Reference Lifecycle Serialization
- **Unconditional Category-Hierarchy Locking (`PolicyMasterService`):** `Update*` and `Set*StatusAsync` for `AllocationPolicy`, `PutawayStrategyRule`, and `PickingPolicy` now unconditionally acquire `ExecuteWithGlobalHierarchyLockAsync` outermost (never relying solely on mutable pre-lock `ItemCategoryId` snapshots), preserving `GlobalHierarchy -> OperationalCommitment/FacilityHierarchy -> ZoneLifecycle` ordering.
- **In-Lock Zone Revalidation:** `SetPutawayStrategyStatusAsync` and `SetSlottingPolicyStatusAsync` re-read `PreferredZoneId` / `ZoneId` inside the lock, acquire `ExecuteWithZoneLifecycleLockAsync` if the zone reference changed since pre-lock read, and revalidate `ValidateCategoryExistsAsync` and `ValidateZoneExistsAsync` before activating.
- **Live PostgreSQL Concurrency (`PG-91`):** Added `Barrier(2)` multi-context concurrency tests in `Mdm24PostgresCheck.cs` verifying `SetAllocationPolicyStatusAsync(true)` vs `SetItemCategoryStatusCommand(false)` and `SetPutawayStrategyStatusAsync(true)` vs `UpdateWarehouseZoneStatusCommand(false)` serialize cleanly with zero deadlocks and zero invalid active references.

### Verification Summary
- **`.NET` Suite (`dotnet test Warehouse3PL.slnx --no-restore`):** `1,509 / 1,509` passed (`0` failed, `0` skipped).
- **Frontend & E2E:** `tsc --noEmit` + `vite build`, `111 / 111` Vitest, and `34 / 34` Playwright Chromium E2E.
- **Live PostgreSQL 16 & Redis 7 (`Phase73PostgresCheck`, `PG-1`–`PG-91`):** Verified in GitHub Actions CI (`rollback-retry` + `.NET Unit & Security Regression Tests`).
- **Remaining Limitations:** Exhaustive multi-node/stress concurrency testing is deferred to `MDM-2.7`; standalone `AllocationPolicy` / `PickingPolicy` UI screens remain deferred to UI backlog.

---

## 7. C01 Final Micro-Patch Addendum

**Baseline:** `925782a8065d3be9d7ac7cd86dd6bdf6b328b066`  
**Schema Migrations:** None added.

- **Ambiguous Canonical Hazard Matching (`OperationalSafetyFloorValidator`):** Replaced independent `Any()` allowlist matching with canonical set intersection (`effectiveAllowedClasses = zoneAllowedClasses ∩ profileAllowedClasses`, or `zoneAllowedClasses` when profile allowlist is unset) and `All()` enforcement (`itemCanonicalClasses.All(c => effectiveAllowedClasses.Contains(c))`).
- **Behavior:** Legacy-only ambiguous classifications such as `Class9` (`{ LithiumBattery, EnvironmentalHazard }`) fail closed unless every mapped classification is permitted by the combined zone and storage-profile restrictions; an explicit compatible structured `HazardClassification` (e.g., `LithiumBattery`) resolves the ambiguity; contradictory zone/profile restrictions cannot approve an item via independent `Any()` matches; existing unambiguous legacy aliases remain supported.
- **Verification:** `1,509 / 1,509` `.NET` unit & integration tests passed (including expanded `Mdm24C01_*` assertions in `Mdm24PoliciesAndSafetyFloorTests.cs`) and `PG-1`–`PG-91` verified in GitHub Actions CI.
- **Deferred Concurrency Limitation (`PG-91`):** `PG-91` exercises deterministic `Barrier(2)` two-party races for policy activation vs category/zone deactivation on live PostgreSQL 16; exhaustive multi-party interleaving, lock-contention stress, and cross-endpoint race matrices remain deferred to `MDM-2.7`.
