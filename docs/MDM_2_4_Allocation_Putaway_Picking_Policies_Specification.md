# MDM-2.4 — Allocation, Putaway & Picking Policies Specification

**Stage:** MDM-2.4 (Master Data Management — Operational Policies & Safety Floor)  
**Baseline:** `5f0f9102655a78013b6d1382bb97aa2b1b6e4def` (Accepted MDM-2.3)

---

## 1. Policy Ownership & Scope Model (`MDM04-R05` / `MDM24-D01`)

All policy master entities implement `IOptionalTenantEntity` (`Guid? ClientId`) and carry an explicit `PolicyScope` enum (`FacilityDefault` when `ClientId IS NULL`, `ClientOverride` when `ClientId IS NOT NULL`):

| Entity | Table | Category / Zone Scoping | Unique Active Constraint |
|---|---|---|---|
| `AllocationPolicy` | `allocation_policies` | `FacilityId`, `ClientId?`, `ItemCategoryId?` | `ux_allocation_policies_scope_active` (`NULLS NOT DISTINCT`) |
| `PutawayStrategyRule` | `putaway_strategy_rules` | `FacilityId`, `ClientId?`, `ItemCategoryId?`, `Sequence` | `ux_putaway_rules_facility_default_seq` / `ux_putaway_rules_client_override_seq` |
| `PickingPolicy` | `picking_policies` | `FacilityId`, `ClientId?`, `ItemCategoryId?` | `ux_picking_policies_scope_active` (`NULLS NOT DISTINCT`) |
| `SlottingPolicy` | `slotting_policies` | `FacilityId?`, `ClientId?`, `ZoneId?` | `ck_slotting_policies_scope_client` |
| `ProductAffinityPolicy` | `product_affinity_policies` | `FacilityId?`, `ClientId?` | `ck_product_affinity_policies_scope_client` |

### Deterministic Resolution Precedence
1. `ClientOverride` (`ClientId == request.ClientId`) + matching `ItemCategoryId`
2. `ClientOverride` (`ClientId == request.ClientId`) + general (`ItemCategoryId == null`)
3. `FacilityDefault` (`ClientId == null`) + matching `ItemCategoryId`
4. `FacilityDefault` (`ClientId == null`) + general (`ItemCategoryId == null`)

Tie-breakers: `Priority` ascending, then `Id` ascending, filtered by `IsActive && !IsDeleted` and effective date window (`EffectiveFromUtc <= nowUtc` and `EffectiveToUtc is null or >= nowUtc`).

---

## 2. Unified Operational Safety Floor (`MDM24-D02`)

`IOperationalSafetyFloorValidator` (`OperationalSafetyFloorValidator`) enforces a single authoritative safety floor across putaway, allocation, picking, slotting, and inventory transfers:

- **Thermal Bands:**
  - `Frozen`: `zone != null && zone.TempMaxC <= -18m` (and `TempMinC <= TempMaxC` if set)
  - `Refrigerated`: `zone != null && zone.TempMaxC in [2m, 8m]` (and `TempMinC >= 2m` if set)
  - `TemperatureControlled`: `zone != null && zone.TempMinC >= 15m && zone.TempMaxC <= 25m`
  - `Ambient`: rejects `ColdStorage` or `TempMaxC <= 8m` unless dynamic overflow is explicitly permitted by the effective putaway strategy.
- **Hazmat Compatibility (Fail-Closed):**
  - Hazardous items (`HazardClassification != None` or `!string.IsNullOrWhiteSpace(HazardClass)`) require `WarehouseZone.IsHazmatApproved` or `LocationStorageProfile.IsHazmatApproved`.
  - When `AllowedHazardClassesCsv` is configured on the zone or storage profile, the item's `HazardClass` or `HazardClassification` must match an allowed token; otherwise evaluation fails closed.

---

## 3. Policy Master Management APIs & Authorization

- `AllocationPoliciesController` (`/api/v1/outbound/allocation-policies`)
- `PutawayStrategyController` (`/api/v1/putaway/strategies`)
- `PickingPoliciesController` (`/api/v1/outbound/picking-policies`)
- `SlottingOptimizationController` (`/api/v1/analytics/slotting/policies`)
- `ProductAffinityPoliciesController` (`/api/v1/analytics/affinity-policies`)

Authorization rules (`PolicyMasterAuthorization`):
- **FacilityDefault (`ClientId == null`)**: Only authorized Staff with facility/admin authority may create, update, toggle status, or delete. Client and Driver accounts receive `403 Forbidden`.
- **ClientOverride (`ClientId != null`)**: Authorized Staff for the facility OR Client users owning that `ClientId` with active `ClientFacilityAccess` and required permission. Cross-tenant Client writes and Driver accounts receive `403 Forbidden`.
- **Configuration Consistency**: All 5 policy entities are mapped in `ConfigurationScopeMapper` for atomic scope epoch increments and outbox tracking.

---

## 4. `ClientOperationalPreference` Operational Consumers

All 7 `ClientOperationalPreference` fields are resolved via `ClientOperationalPreferenceResolver` (preferring facility-specific override over client-wide default):
1. `RequireAsnBeforeReceiving` -> `StartReceivingSessionCommand`
2. `DefaultReceivingZoneId` -> `StartReceivingSessionCommand` / `PutawayLocationSelector`
3. `DefaultOrderPriority` -> `CreateOutboundOrderCommand`
4. `DefaultShippingZoneId` -> `ShipmentConsolidationService.CreateShipmentAsync`
5. `AllowPartialShipments` -> `ShipmentConsolidationService.ConfirmDispatchCustodyAsync`
6. `RequireQcInspectionOnReturns` -> `ReturnReceivingService.PostReturnInventoryAsync`
7. `AllowLotMixingInLocation` -> `PutawaySafetyValidator`

---

## 5. Carry-Forward `MDM23-N01` Hardening

- `ConfirmPutawayTaskCommand` & `ConfirmPutawayCommand`: acquire `AcquireSharedItemLifecycleLocksAsync` and reload `Item`/`Lot` under lock before stock mutation.
- `PickExecutionService.ConfirmPickAsync` & `ReportShortPickAsync`: acquire `AcquireSharedItemLifecycleLocksAsync`, reload `Item` (with `Barcodes` & `PackagingUnits`) and `Lot` under lock, enforce `PickingPolicy` short-pick rules, and use `StockOnHand.RestoreAllocatedQuantity` on short-pick release.
- `PackingExecutionService.PackItemAsync`: reload `Item` (with `Barcodes` & `PackagingUnits`) under lock and reject inactive/deleted items.
- `AllocationExecutionService.ExecuteOrderDeallocationAsync` & `ReleaseAllocationAsync`: acquire `AcquireStockAllocationLocksAsync` and reload `StockOnHand`/`Lot` under lock before restoring allocated quantities.
- `CancelOutboundOrderCommand`: executes transactionally under item + stock locks, releases active `InventoryAllocations`, and restores `StockOnHand` respecting `Lot.QaStatus`.
