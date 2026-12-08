# MDM-4.2 — Fleet, Driver, Dispatch Policy, Conditional VCTS & Consolidated R01–R05 + F01–F03 Remediation Report

- **Branch:** `feature/phase-7-enterprise-frontend`
- **R01–R05 Baseline:** `65c6b8543ea0b30bbb3bdd965e5e5d9cfba430e8` (CI Run `47847363040` — Success)
- **F01–F03 Remediation Baseline:** `9919cfc9b558262daf0554d8d9b5814d6ce8a308`
- **Verified Implementation Commit SHA:** `2be31a9c74bf2f29fb52917cd7daf0843a6b7bcd`
- **CI Verification Run:** [Run `48050266847`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48050266847) — **Success** (`.NET Unit & Security Regression Tests`, `rollback-retry` `PG-1`–`PG-130`, and `MDM-2.6 Live Backend Playwright E2E` all completed successfully)
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`

---

## 1. Consolidated Remediation Summary (R01–R05)

### R01 — Authorization & Related-Resource Isolation (`FleetDispatchAuthorization`, Controllers)
- Reconciled `User.AssignedFacilityId` as the sole authoritative database facility assignment in this codebase (no `UserFacilityAssignments` table exists in `src/`).
- Added `VerifyStaffWriteCallerAsync`, `AuthorizeDriverUserBindingAsync`, `AuthorizeDefaultDriverReferenceAsync`, and `FilterAuthorizedCarrierMasterIdsAsync` in `FleetDispatchAuthorization`.
- Eliminated lookup-before-auth `404` existence oracles across `FleetController`, `DispatchPoliciesController`, and `DispatchController` by validating caller identity and permissions prior to entity lookup.
- Enforced authorization on both existing and proposed `(ClientId, FacilityId, CarrierMasterId)` scopes during `UpdateDriver`, `UpdateVehicle`, `UpdateDispatchPolicy`, and all lifecycle transitions (`Activate`, `Suspend`, `Retire`, `Maintenance`, `Archive`).
- Validated `DefaultDriverProfileId` ownership, facility/carrier compatibility, `Active` status, and non-client-restricted scope on `CreateVehicle` / `UpdateVehicle`.
- Validated bound `UserId` (`UserType.Driver`, `Status == Active`, `Driver` role, matching `ClientId` and `AssignedFacilityId`) on `CreateDriver` / `UpdateDriver`.
- Separated read-only VCTS evaluation (`GET /api/v1/outbound/dispatch/shipments/{shipmentId}/vcts-readiness`, `persistSnapshot: false`) from persisted snapshot mutation (`POST /api/v1/outbound/dispatch/shipments/{shipmentId}/evaluate-vcts`, requiring `Permissions.Dispatch.ManageRuns` + `AuthorizeWriteAsync`).
- Restricted `UserType.Client` reads on `DriverProfile` and `VehicleFleet` (no global/cross-client driver exposure) and redacted driver PII (`PhoneNumber`, `Email`, `MaskedNationalId`, masked `LicenseNumber`) on client-facing responses.

### R02 — Fleet Assignment, Custody Integrity & Concurrency
- Updated `FleetDispatchService.AssignFleetToShipmentAsync` inside `ExecuteWithShipmentLockAsync` (`FOR UPDATE`) to:
  - Reject modifications when any active `Package` has `CurrentTrackingStatus == TrackingMilestoneStatus.Delivered`.
  - Validate `driver.CarrierMasterId` and `vehicle.CarrierMasterId` against `shipment.CarrierCode` and against each other.
  - Validate `driver.UserId` via `OutboundOperationalAuthorization.ValidateAssignableDriverAsync`.
  - Maintain a consistent invariant across `DriverProfileId`, `AssignedDriverUserId`, and `CustodyStatus` (clearing `AssignedDriverUserId` when driver is cleared/external; resetting `CustodyStatus` to `PendingHandover` on dispatched reassignment or `Revoked` when clearing driver on a confirmed dispatched shipment).
- Added `.IsConcurrencyToken()` on `ConfigRevision` (`DriverProfileConfiguration`, `VehicleFleetConfiguration`, `DispatchPolicyConfiguration`) and `DispatchPolicy.Version`, plus `AreNullsDistinct(false)` (`NULLS NOT DISTINCT`) on composite unique indexes via additive migration `20261207124706_MDM4_2_FleetIndexAndConcurrencyHardening`.
- Added `ExpectedVersion` optimistic concurrency support on `ConfirmDispatchCustodyRequest` / `ConfirmDispatchCustodyCommand`, `AddPackageToShipmentRequest`, and `RemovePackageFromShipmentRequest`, and incremented `shipment.Version++` across shipment mutations.
- Revalidated `DriverProfile`, `VehicleFleet` capacity/eligibility, and `DriverProfile.UserId` consistency at `ConfirmDispatchAsync` (and revalidated `VehicleFleet` capacity on `AddPackageToShipmentAsync`), while preserving multi-shipment vehicle loads.

### R03 — Dispatch Policy & Conditional VCTS Correctness
- Updated `ResolveEffectivePolicyAsync` to enforce active `CarrierMaster` status/country compatibility, strict `EffectiveToUtc > now` expiry, and strict `CountryCode` matching.
- Updated `EvaluateVctsReadinessAsync` to:
  - Acquire `ExecuteWithShipmentLockAsync` and increment `shipment.Version++` when `persistSnapshot: true`, and reject overwriting historical `Dispatched`/`Cancelled` VCTS snapshots.
  - Enforce `CountryCompliancePolicy` governance (`ApprovalStatus == VerifiedApproved`, `EffectiveFromUtc <= now`, `EffectiveToUtc > now`).
  - Resolve consignor Nepal PAN strictly from `Shipment.IssuingLegalEntityId`, `Facility.DefaultLegalEntityId`, or `IFinancialConfigurationResolver.ResolveAsync` (never substituting an unrelated Nepal `LegalEntity`).
  - Mark `VctsConsignmentThresholdAmount` unresolved (`MissingRequiredData`) when configured without an authoritative shipment monetary value.
  - Validate complete consignee destination address (`RecipientName`, `AddressLine1`, `City`, `CountryCode`) across all active packages.
  - Remain strictly pre-connector (`ExternalSubmissionPerformed == false`, no external DRI calls).

### R04 — Public Tracking Security
- Enforced URL-safe token format validation (`^[A-Za-z0-9_-]{16,128}$`) and uniform `404 NotFound` fail-closed responses for expired, revoked, exhausted, or invalid tokens (no `422` existence/state oracle).
- Implemented atomic `AccessCount` increment (`ExecuteUpdateAsync` with `!RevokedAtUtc.HasValue && ExpiresAtUtc > now && AccessCount < MaxAccessCount` on relational PostgreSQL; entity fallback for InMemory unit tests).
- Enforced non-deleted, ownership-consistent `Package` verification (`ClientId` & `FacilityId` match) and scoped milestone queries returning normalized public milestone descriptions only.
- Added `Cache-Control: no-store, no-cache, must-revalidate`, `Pragma: no-cache`, `X-Robots-Tag: noindex, nofollow`, and `Referrer-Policy: no-referrer` headers on `PublicTrackingController`, IP rate limiting (`PublicTrackingPolicy`, 60 req/min) in `Program.cs`, Serilog path token redaction, and `PublicToken` masking on list responses for non-`ManageRuns` callers.
- Cleared prior tracking state in `PublicTrackingPage.tsx` on token change and error.

### R05 — Working Frontend & Operational Acceptance
- Added full Edit modals (`PUT` support), authorized Facility/Client/Carrier scope selectors, Driver–User binding (`userId`), Default Driver assignment (`defaultDriverProfileId`), and remaining lifecycle actions (`Retire`, `Suspend`) to `FleetAndDispatchPolicyAdminPage.tsx`.
- Filtered operational dropdowns in `DispatchAndCourierPage.tsx` by shipment `facilityId`, `clientId`, and `carrierCode`-compatible carriers, added auto-selection of vehicle `defaultDriverProfileId`, and added the Dispatched reassignment audit reason input and in-modal error banner.
- Extended `e2e-live/mdm42-live-fleet.spec.ts` into 3 serial tests executing browser-driven Fleet/Vehicle/Policy Create + Edit + Activate, Dispatch Board fleet assignment + Default Driver auto-selection + VCTS evaluation, Public Tracking Share + anonymous `/track/:token` + Revoke + denied verification, responsive mobile layout (`375x812`), and Client `403 Forbidden` RBAC verification.

---

## 2. File & Migration Inventory (R01–R05 Delta: `65c6b85..98051c8`)

- **Migrations:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261207124706_MDM4_2_FleetIndexAndConcurrencyHardening.cs` (+ `.Designer.cs`, `ApplicationDbContextModelSnapshot.cs`)
- **Backend Application & Security:**
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IShipmentConsolidationService.cs`
  - `src/Core/Warehouse3PL.Application/Common/Security/FleetDispatchAuthorization.cs`
  - `src/Core/Warehouse3PL.Application/Features/Outbound/Shipping/Commands/ConfirmDispatchCustodyCommand.cs`
- **Backend Infrastructure & WebApi:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/DriverProfileConfiguration.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/VehicleFleetConfiguration.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/DispatchPolicyConfiguration.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/FleetDispatchService.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/ShipmentConsolidationService.cs`
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/FleetController.cs`
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/DispatchPoliciesController.cs`
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/DispatchController.cs`
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/PublicTrackingController.cs`
  - `src/Presentation/Warehouse3PL.WebApi/Program.cs`
- **Frontend & Tests:**
  - `src/UI/Nexus3PLFrontend/src/types/fleet.ts`
  - `src/UI/Nexus3PLFrontend/src/services/fleetApi.ts`
  - `src/UI/Nexus3PLFrontend/src/pages/admin/FleetAndDispatchPolicyAdminPage.tsx`
  - `src/UI/Nexus3PLFrontend/src/pages/transportation/DispatchAndCourierPage.tsx`
  - `src/UI/Nexus3PLFrontend/src/pages/transportation/PublicTrackingPage.tsx`
  - `src/UI/Nexus3PLFrontend/src/test/fleet-dispatch-policies.test.tsx`
  - `src/UI/Nexus3PLFrontend/e2e-live/mdm42-live-fleet.spec.ts`
  - `src/UI/Nexus3PLFrontend/playwright.live.config.ts`
  - `tests/Warehouse3PL.UnitTests/Transportation/Mdm42FleetDispatchVctsTests.cs`
  - `tests/verification/Phase73PostgresCheck/Mdm42PostgresCheck.cs`

---

## 3. Verification & Concurrency Evidence

| Check | Scope | Result |
|---|---|---|
| `.NET Unit & Security Regression Tests` (`tests/Warehouse3PL.UnitTests`) | 1,575 tests including `Mdm42FleetDispatchVctsTests` (R01–R04 positive/negative auth, PII redaction, read-only VCTS, unrelated NP PAN rejection, historical snapshot immutability, uniform 404 fail-closed tracking) | **1,575 / 1,575 passed** (CI Run `47847363040`) |
| `Phase73PostgresCheck` (`PG-1`–`PG-129` in CI `rollback-retry`) | PostgreSQL 16 migrations + `Mdm42PostgresCheck` (`PG-129`: `MaxAccessCount=1` concurrent PostgreSQL race -> 1 success / 1 fail-closed; stale `ExpectedVersion` -> `ConcurrencyException`; driver suspension vs `ConfirmDispatchAsync`; deleted package fail-closed) | **Passed** (CI Run `47847363040`) |
| Frontend Production Build (`tsc --noEmit && vite build`) | Full TypeScript + Vite bundle | **Passed** |
| Frontend Vitest (`npx vitest run --maxWorkers=1`) | 17 test files including `fleet-dispatch-policies.test.tsx` (create/edit/activate, Client 403, `PublicTrackingPage` state clearing on invalid token) | **137 / 137 passed** |
| Live Backend Playwright E2E (`MDM-2.6` + `mdm42-live-fleet.spec.ts`) | Live PostgreSQL 16 + Redis 7 + WebApi + Vite preview across all 6 E2E specs including `mdm42-live-fleet.spec.ts` Tests 1–3 | **Passed** (CI Run `47847363040`) |


---

## 4. Final Acceptance Remediation (F01–F03 & C01–C06)

### F01 — Transactional Fleet Lifecycle Protection (`IApplicationDbContext`, `ApplicationDbContext`, `FleetDispatchService`, `ShipmentConsolidationService`)
- Added `ExecuteWithFleetLifecycleLockAsync` (exclusive `pg_advisory_xact_lock` + `FOR UPDATE` on `driver_profiles` / `vehicle_fleets` in PostgreSQL; deterministic `SemaphoreSlim` fallback in InMemory) and `AcquireFleetUsageLocksAsync` (shared `pg_advisory_xact_lock_shared` so legitimate consolidated multi-shipment loads are not unnecessarily blocked while serializing against concurrent master lifecycle/config mutations).
- Enforced strict global canonical lock ordering across all operational and master paths: `Shipment -> Package -> DriverProfile -> VehicleFleet`.
- Wrapped `UpdateDriverAsync`, `ActivateDriverAsync`, `SuspendDriverAsync`, `RetireDriverAsync`, `CreateVehicleAsync`, `UpdateVehicleAsync`, `ActivateVehicleAsync`, `SetVehicleMaintenanceAsync`, `SuspendVehicleAsync`, and `RetireVehicleAsync` in `ExecuteWithFleetLifecycleLockAsync`, with fresh post-lock reads and validation.
- Acquired `AcquireFleetUsageLocksAsync` inside `AssignFleetToShipmentAsync`, `AssignShipmentDriverCommand`, `AcknowledgeShipmentCustodyCommand`, `AddPackageToShipmentAsync`, and `ConfirmDispatchAsync` prior to reading/validating `DriverProfile` and `VehicleFleet`.

### F02 — Unified Fleet & Driver Identity Invariant (`OutboundOperationalAuthorization`, `AssignShipmentDriverCommand`, `AcknowledgeShipmentCustodyCommand`, `FleetDispatchService`, `ShipmentConsolidationService`)
- Added `OutboundOperationalAuthorization.ValidateFleetCarrierCompatibilityAsync` to validate `DriverProfile.CarrierMasterId` and `VehicleFleet.CarrierMasterId` against active status, facility/client/country scope, and the authoritative scoped `CarrierMaster` for the shipment (eliminating cross-scope `CarrierCode` string spoofing).
- Reconciled `AssignShipmentDriverCommand`, `AssignFleetToShipmentAsync`, `AcknowledgeShipmentCustodyCommand`, and `ConfirmDispatchAsync`:
  - `DriverProfileId` and `AssignedDriverUserId` cannot become contradictory; legacy `AssignShipmentDriverCommand` remains supported when compatible, switches `DriverProfileId` if a compatible active profile exists for the new driver user, rejects contradictory overrides, and clears both fields on revocation while preserving immutable `ShipmentCustodyTransfer` records.
  - `AcknowledgeShipmentCustodyCommand` acquires shared fleet locks and revalidates `DriverProfile` eligibility, scope, user binding, and carrier compatibility.
  - `ConfirmDispatchAsync` revalidates staff facility authorization, active facility/client status, fresh post-lock `DriverProfile`/`VehicleFleet` eligibility & capacity, authoritative carrier compatibility, and `ValidateAssignableDriverAsync`.
- Added targeted regression test `F02_UnifiedDriverIdentity_And_AuthoritativeCarrierCompatibility_EnforcedAcrossLegacyAndFleetEntryPoints` in `Mdm42FleetDispatchVctsTests.cs`.

### F03 — Mandatory Live Operational Acceptance & PG-130 Concurrent Races (`Mdm42PostgresCheck.cs`, `mdm42-live-fleet.spec.ts`)
- Added **`PG-130`** in `tests/verification/Phase73PostgresCheck/Mdm42PostgresCheck.cs` executing genuine concurrent PostgreSQL races across independent DI scopes / `ApplicationDbContext` instances:
  - `130-A`: Barrier-synchronized `AssignFleetToShipmentAsync` vs `SuspendDriverAsync` + post-suspension `ConfirmDispatchAsync` rejection.
  - `130-B`: Deterministic in-flight `SuspendDriverAsync` lock hold vs `ConfirmDispatchAsync` (proves `ConfirmDispatchAsync` blocks behind exclusive lock and rejects on freshly committed `Suspended` state).
  - `130-C`: Deterministic in-flight `UpdateVehicleAsync` capacity downgrade (`1000kg -> 10kg`) vs `ConfirmDispatchAsync` (`VEHICLE_WEIGHT_CAPACITY_EXCEEDED`).
  - `130-D`: Barrier-synchronized `RetireVehicleAsync` vs `AssignFleetToShipmentAsync`.
  - `130-E`: Concurrent `RevokePublicTrackingShareAsync` vs `ResolvePublicTrackingByTokenAsync`, expired share (`expires_at_utc` via `WHERE share_id = ...`, C01) fail-closed check, and resolution of an existing active share after package soft-deletion returning `null`.
- Completed `src/UI/Nexus3PLFrontend/e2e-live/mdm42-live-fleet.spec.ts` with deterministic persisted fixtures (C02–C06 + tote handling unit fixture + `apiPostJson` `isSuccess` assertion) and zero conditional skips, executing in browser:
  - Fleet/Vehicle/DispatchPolicy Create + Edit + Activate on a dedicated Nepal facility (`NP`).
  - Capacity rejection (`1kg` vehicle vs `5kg` shipment -> HTTP `>= 400` + modal alert).
  - Fleet assignment + Default Driver auto-selection (`200`).
  - Nepal VCTS `MissingRequiredData` evaluation (`200`, `blocksDispatch: true`) + Dispatch rejection (`>= 400` + handover modal alert).
  - Nepal PAN correction (`LegalEntity` + `Facility.DefaultLegalEntityId`) -> VCTS `ReadyPendingConnector` (`externalSubmissionPerformed: false`) -> successful Dispatch (`200`, `shipment-dispatched-banner`).
  - Unconditional `PublicTrackingShare` creation (`201`), anonymous `/track/:token` access (`200`), admin Revoke (`200`), and post-revoke denied access (`404` + alert + tracking number cleared).
  - Responsive mobile (`375x812`) layout and Staff, Client (`403` / `shipping-access-denied`), and Driver (`403` / `shipping-access-denied` / Courier Handheld only) RBAC boundaries.

### Final F01–F03 Verification Evidence
| Check | Scope | Result |
|---|---|---|
| `.NET Unit & Security Regression Tests` | `1,576` tests including `F02_UnifiedDriverIdentity_And_AuthoritativeCarrierCompatibility_EnforcedAcrossLegacyAndFleetEntryPoints` | **1,576 / 1,576 passed** (local & CI Run `48050266847`) |
| `Phase73PostgresCheck` (`PG-1`–`PG-130`) | PostgreSQL 16 migrations + `PG-129` + `PG-130` genuine concurrent fleet lifecycle & public tracking races | **Passed** (CI Run `48050266847`) |
| Frontend Build & Vitest | `tsc --noEmit && vite build` + `npx vitest run --maxWorkers=1` | **Passed** (`17 / 17` files, `137 / 137` tests) |
| Live Backend Playwright E2E | All 8 live E2E scenarios including unconditional `mdm42-live-fleet.spec.ts` Tests 1–3 | **Passed** (CI Run `48050266847`) |
