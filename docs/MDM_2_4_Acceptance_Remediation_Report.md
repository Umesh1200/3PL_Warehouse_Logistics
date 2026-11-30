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
