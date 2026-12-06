# MDM-4.1 — Carrier, Service, Zone & Rate Masters Implementation & Verification Report

**Stage:** MDM-4.1 — Carrier, Service, Zone & Rate Masters (including Consolidated Acceptance Remediation R01–R03)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Verified Implementation SHA:** `59cc0ffc232e866b4fd7e11fb9215204955aa6ec`  
**Previous MDM-3 Accepted Baseline:** `eaa50ff232dfb2aa3f10665b510bdeb20173f429`  
**Preserved `main` / `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  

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
  - Rejects unauthenticated (`401`), inactive/deleted accounts, `UserType.Driver` (`403`), forged `SuperAdmin` claims (`403`), empty GUIDs, and conflicting `X-Tenant-Id` / `X-Facility-Id` headers (`422`).
  - Enforces scope before list filtering, detail retrieval (`Get*ById`), mutations, parent carrier/zone child operations (`AddService`/`UpdateService`/`SetServiceStatus`/`AddZoneRule`/`RemoveZoneRule`), and quote/zone resolution.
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

---

## 2. Verification Results

| Check | Scope | Result | Reference |
| :--- | :--- | :--- | :--- |
| `.NET` Unit & Security Regression Tests | `Warehouse3PL.UnitTests.csproj` (includes `Mdm41CarrierMasterTests` & `Mdm41RemediationR01R03Tests`) | **1,571 / 1,571 passed** (0 failed, 0 skipped) | Local on `59cc0ff` + CI |
| `Phase73PostgresCheck` Build | `Phase73PostgresCheck.csproj` | **Build succeeded** (0 warnings, 0 errors) | Local on `59cc0ff` |
| PostgreSQL Rollback-Retry & Verification | `rollback-retry` (`PG-1`–`PG-128`) | **Passed (`success`)** | [CI Run #373](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47658717139) |
| Frontend Production Build | `tsc --noEmit && vite build` | **Passed (0 errors)** | Local build |
| Frontend Vitest Suite | `npx vitest run --maxWorkers=1` | **16 / 16 files, 133 / 133 tests passed** | Local Vitest |
| Live Backend Playwright E2E | `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`mdm26`, `mdm27`, `mdm36`, `mdm41`) | **Passed (`success`)** on `8859136` ([Run #372](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47656937330)); re-verifying on `HEAD` | Pending CI Run #374 |

---

## 3. Repository State & Scope Boundaries
- `main` and `origin/main` remain untouched at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- `TD-01` remains separate; `MDM-4.2` and external commercial carrier connectors (`MDM-5.2`) have not been started.
- Ready for independent MDM-4.1 acceptance review.
