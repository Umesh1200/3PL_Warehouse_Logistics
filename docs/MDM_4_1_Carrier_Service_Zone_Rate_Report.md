# MDM-4.1 — Carrier, Service, Zone & Rate Masters Implementation & Verification Report

**Stage:** MDM-4.1 — Carrier, Service, Zone & Rate Masters (including R01–R03, C01, and Final Remediation F01–F03)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Verified Implementation SHA:** `61b56b2abc0ecc94d27ef19f7f2369e25d337180`  
**Previous MDM-3 Accepted Baseline:** `eaa50ff232dfb2aa3f10665b510bdeb20173f429`  
**Preserved `main` / `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**CI Run:** [GitHub Actions Run #379 (47774337126)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47774337126) — **All 3 jobs passed (`success`)**

---

## 1. Scope & Architecture Summary

MDM-4.1 replaces hardcoded carrier rate/adapter assumptions with dynamic Carrier, Service, Shipping Zone, and Carrier Rate Agreement master data across the backend, PostgreSQL schema, and Nexus3PL frontend, while keeping external commercial carrier connectors explicitly gated under MDM-5.2.

### 1.1 Backend & PostgreSQL Schema
- **Domain Enums & Entities:**
  - `src/Core/Warehouse3PL.Domain/Enums/CarrierMasterEnums.cs`: `CarrierMode`, `CarrierIntegrationMode` (`Simulated = 1`, `ManualLabel = 2`, `ExternalConnector = 3`), `CarrierMasterStatus`, `ShippingZoneType`.
  - `src/Core/Warehouse3PL.Domain/Entities/Transportation/CarrierMaster.cs`, `CarrierService.cs`, `ShippingZone.cs`, `ShippingZoneRule.cs` (including deterministic `ShippingZoneRule.MatchScore(...)`).
  - `src/Core/Warehouse3PL.Domain/Entities/Billing/CarrierRateAgreement.cs`: additive optional `CarrierMasterId`, `CarrierServiceId`, `ShippingZoneId` foreign keys.
- **EF Core & Additive Migration:**
  - `CarrierMasterConfiguration.cs`, `CarrierServiceConfiguration.cs`, `ShippingZoneConfiguration.cs`, `ShippingZoneRuleConfiguration.cs`, updated `CarrierRateAgreementConfiguration.cs`, `IApplicationDbContext.cs`, `ApplicationDbContext.cs`.
  - Additive migration `20261206105724_MDM4_1_CarrierServiceZoneAndRateMasters.cs`.
- **Services, Adapter Factory & Seeder:**
  - `CarrierMasterService.cs` & `CarrierAdapterFactory.cs` (`ICarrierMasterService`, `ICarrierAdapterFactory`), `SimulatedCarrierService.cs`, `DependencyInjection.cs`, and `ReferenceCatalogSeeder.cs` (seeds `SIM-FEDEX`, `SIM-UPS`, `SIM-USPS`, `SIM-FREIGHT`).
- **Controllers:**
  - `CarriersController.cs` (`/api/v1/carriers`), `ShippingZonesController.cs` (`/api/v1/shipping-zones`), `CarrierRateAgreementsController.cs` (`/api/v1/carrier-rate-agreements`).

### 1.2 Consolidated Acceptance Remediation (R01–R03)
- **R01 — Authorization & Resource Isolation (`CarrierMasterAuthorization.cs`):**
  - Enforces DB-authoritative `Users`, `UserRoles`, `RolePermissions`, `AssignedFacilityId`, `AssignedClientId`, and active `ClientFacilityAccess` checks.
  - Rejects unauthenticated (`401`), inactive/deleted accounts, `UserType.Driver` (`403`), forged `SuperAdmin` claims (`403`), empty GUIDs, and conflicting `X-Tenant-Id` / `X-Facility-Id` headers (`400`).
  - Enforces scope before list filtering, detail retrieval (`Get*ById`), mutations, parent carrier/zone child operations, and quote/zone resolution.
  - Blocks facility-scoped Staff from creating or modifying global, country-level, or client-wide (`FacilityId == null`) masters while preserving authorized global reference reads and legitimate Client/Staff operational access.
- **R02 — Deterministic Resolution & UOM Pricing (`CarrierMasterService.cs`, `CarrierAdapterFactory.cs`):**
  - Requires exact `CarrierMasterId` matching when populated; permits `CarrierCode` matching only for legacy agreements without `CarrierMasterId`.
  - Prevents global zone resolution (`carrierMasterId == null`) from selecting carrier-specific zones, and prevents absent facility context (`originFacilityId == null`) from implicitly matching facility-specific zones.
  - Validates carrier, service, zone, country, facility, and client compatibility during zone and rate agreement creation.
  - Implements explicit UOM pricing semantics via `CarrierRateAgreement.CalculateRating`: `KG`, `LB` (kg→lb and cm→in dimensional conversion), `SHIPMENT`/`FlatFee`, and `UNIT`/`PIECE` (requires positive `PieceCount`, rejecting weight-only calculation contexts with `ValidationException`).
  - Stabilizes tie-breaking across overlapping agreements (`SpecificityScore` → `Version` → `EffectiveFromUtc` → `AgreementCode` → `Id`).
- **R03 — Operational Carrier Integration (`SimulatedCarrierService.cs`, `CarrierAdapterFactory.cs`, `ShippingLabelService.cs`):**
  - Makes persisted `CarrierMaster` and `CarrierService` configuration authoritative in `GetRatesAsync` and `CreateShipmentAsync`: inactive, suspended, retired, incompatible, label-disabled, missing-service, and `ExternalConnector`-gated carriers are rejected without falling back to legacy hardcoded rates.
  - Computes `CreateShipmentAsync` `RateCharged`, `Currency`, and `IsSimulated` from `ResolveCarrierAndRateAsync` for persisted carriers, and preserves `IsSimulated = carrierResponse.IsSimulated` in `ShippingLabelService`.
  - Blocks `ExternalConnector` fabrication in `VoidShipmentAsync` and `TrackShipmentAsync`, while preserving historical shipment tracking/voiding and explicitly-identified simulated fallback for unconfigured dev/legacy carrier codes.

### 1.3 Acceptance Remediation C01 (Modal Focus Lifecycle & E2E Determinism)
- **C01-A — `Modal.tsx` Focus Lifecycle & `CarrierMasterAdminPage.tsx`:**
  - Decoupled `Modal.tsx` focus/keydown `useEffect` from inline `onClose` callbacks via `onCloseRef` (`[isOpen]` dependency only), cancelled autofocus timers on cleanup, targeted `.modal-body` inputs without stealing active focus, and restored focus on close.
  - Updated `CarrierMasterAdminPage.tsx` rate agreement field handlers to use functional state updates.
- **C01-B — Deterministic Carrier E2E & Regression Coverage:**
  - Updated `src/UI/Nexus3PLFrontend/e2e-live/mdm41-live-carriers.spec.ts` to assert all required fields (`#ag-curr` = `'USD'`) and native `checkValidity()` before submission.
  - Added Vitest regression tests in `src/UI/Nexus3PLFrontend/src/test/carrier-masters.test.tsx`.

### 1.4 Final Acceptance Remediation (F01–F03)
- **F01 — Authoritative Active Access (`CarrierMasterAuthorization.cs`):**
  - Consolidated `ActiveClientFacilityAccessQuery()` across Client read, Staff read, and Staff write paths: requires `Status == FacilityAccessStatus.Active`, `!RevokedAtUtc.HasValue`, `!Client.IsDeleted && Client.Status == ClientStatus.Active`, and `!Facility.IsDeleted && Facility.IsActive`, plus `EnsureFacilityActiveAsync` for Staff's assigned facility.
  - Verified that `Pending`/inactive relationships without `RevokedAtUtc`, revoked relationships with `RevokedAtUtc`, and active relationships to soft-deleted clients are all rejected (`403 Forbidden`), while global reference carrier reads remain permitted.
- **F02 — Shipping Zone Parent Ownership (`ShippingZonesController.cs`, `CarrierMasterAuthorization.cs`):**
  - Enforced parent `CarrierMaster` client/facility ownership in `FilterAuthorizedZonesAsync`, `EnsureCanReadZoneAsync`, and `EnsureCanResolveZoneAsync` regardless of whether `carrierMasterId` is supplied as a query filter, failing closed on missing or inaccessible parent references while preserving shared global zones.
- **F03 — Indirect Agreement Reference Isolation (`CarrierRateAgreementsController.cs`, `CarrierMasterAuthorization.cs`, `CarrierMasterService.cs`):**
  - Resolved and authorized `CarrierMasterId`, `CarrierServiceId` (and its parent `CarrierMaster`), and `ShippingZoneId` (and its parent `CarrierMaster`) in `AuthorizeRateAgreementWriteReferencesAsync`, `EnsureCanAccessRateAgreementAsync`, and `FilterAuthorizedAgreementsAsync` across agreement creation, list/detail reads, and activate/deactivate lifecycle transitions.
  - In `CarrierMasterService.CreateRateAgreementAsync`, resolved `ShippingZone.CarrierMasterId` even when `CarrierMasterId` and `CarrierServiceId` are both omitted, validating the effective parent carrier against `CarrierCode`, `ClientId`, `FacilityId`, and any explicitly supplied `CarrierMasterId` / `CarrierServiceId`.
  - Rejected contradictory `CarrierMasterId` / `CarrierServiceId` / `ShippingZoneId` combinations (`400 BadRequest`) and prevented omitted `CarrierMasterId` from bypassing parent authorization, while preserving legitimate legacy carrier-code-only agreements (`201 Created`).

---

## 2. Verification Results

| Check | Scope | Result | Reference |
| :--- | :--- | :--- | :--- |
| `.NET` Unit & Security Regression Tests | `Warehouse3PL.UnitTests.csproj` (includes `Mdm41CarrierMasterTests` & `Mdm41RemediationR01R03Tests` covering R01–R03, F01–F03, and same-facility multi-client zone compatibility) | **1,573 / 1,573 passed** (0 failed, 0 skipped) | Local on `61b56b2` + [CI Run #379](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47774337126) |
| `Phase73PostgresCheck` Build & PostgreSQL Verification | `rollback-retry` (`PG-1`–`PG-128`, including F01–F03 live PostgreSQL checks) | **Passed (`success`)** | [CI Run #379](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47774337126) |
| Frontend Production Build | `tsc --noEmit && vite build` | **Passed (0 errors)** | Local on `61b56b2` |
| Frontend Vitest Suite | `npx vitest run --maxWorkers=1` | **16 / 16 files, 134 / 134 tests passed** | Local on `61b56b2` |
| Live Backend Playwright E2E | `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (5/5 live scenarios) | **Passed (`success`)** | [CI Run #379](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47774337126) |

---

## 3. Repository State & Scope Boundaries
- `main` and `origin/main` remain untouched at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- `TD-01` remains separate; `MDM-4.2` and external commercial carrier connectors (`MDM-5.2`) have not been started.
- Ready for independent MDM-4.1 acceptance closure.
