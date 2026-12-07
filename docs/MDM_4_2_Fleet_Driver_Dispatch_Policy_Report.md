# MDM-4.2 — Fleet, Driver, Dispatch Policy & Conditional VCTS Implementation Report

- **Branch:** `feature/phase-7-enterprise-frontend`
- **Implementation Commit SHA:** `f392ffd9ec80a011145efb60f51f1f76b715934b` (following `702fc132a56736624b0f478c58baa8309f2a5291`)
- **CI Verification Run:** [Run `47787196564`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47787196564) — **Success**
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`

---

## 1. Architecture Overview

MDM-4.2 introduces authoritative fleet, driver, dispatch policy, conditional Nepal VCTS readiness (pre-connector, without external DRI submission), and controlled public tracking share capabilities on top of the existing `Shipment`, `Package`, `PublicTrackingShare`, `LegalEntity`, and `CountryCompliancePolicy` entities.

```mermaid
flowchart LR
    UI["Frontend UI\n/app/admin/fleet\n/app/outbound/dispatch\n/track/:token"] --> API["WebApi Controllers\nFleetController\nDispatchPoliciesController\nDispatchController\nPublicTrackingController"]
    API --> Auth["FleetDispatchAuthorization\n(DB-Authoritative Scope)"]
    API --> Svc["FleetDispatchService\nShipmentConsolidationService"]
    Svc --> DB["PostgreSQL / EF Core\nDriverProfiles\nVehicleFleets\nDispatchPolicies\nShipments + PublicTrackingShares"]
    Svc --> Ref["Reference & Compliance\nLegalEntities (NP PAN)\nCountryCompliancePolicies (NP-DRI-VCTS)"]
```

---

## 2. Domain & Entity Relationships

```mermaid
erDiagram
    DriverProfile ||--o{ Shipment : "assigned to"
    VehicleFleet ||--o{ Shipment : "assigned to"
    DispatchPolicy ||--o{ Shipment : "governs"
    Shipment ||--o{ Package : "consolidates"
    Package ||--o{ PublicTrackingShare : "exposes masked view"
    Facility ||--o{ DriverProfile : "scopes"
    Facility ||--o{ VehicleFleet : "scopes"
    Facility ||--o{ DispatchPolicy : "scopes"
    Client ||--o{ DriverProfile : "optional tenant scope"
    Client ||--o{ DispatchPolicy : "optional tenant scope"
```

### New & Extended Domain Artifacts
- **Enums:** `src/Core/Warehouse3PL.Domain/Enums/FleetAndDispatchEnums.cs`
  - `DriverProfileStatus` (`Draft`, `Active`, `Suspended`, `Retired`)
  - `VehicleFleetStatus` (`Draft`, `Active`, `Maintenance`, `Suspended`, `Retired`)
  - `VehicleType` (`Van`, `BoxTruck`, `Flatbed`, `Reefer`, `ContainerTruck`, `Motorcycle`, `Other`)
  - `DispatchPolicyStatus` (`Draft`, `Active`, `Archived`)
  - `VctsReadinessStatus` (`NotRequired`, `MissingRequiredData`, `ReadyPendingConnector`)
- **Entities:**
  - `src/Core/Warehouse3PL.Domain/Entities/Transportation/DriverProfile.cs`
  - `src/Core/Warehouse3PL.Domain/Entities/Transportation/VehicleFleet.cs`
  - `src/Core/Warehouse3PL.Domain/Entities/Transportation/DispatchPolicy.cs`
  - `src/Core/Warehouse3PL.Domain/Entities/Outbound/Shipment.cs` (additive `DriverProfileId`, `VehicleFleetId`, `DispatchPolicyId`, `DispatchPolicyCode`, `VctsReadinessStatus`, `VctsReferenceCode`, `VctsReadinessNotes`)
- **Migration:** `20261207083135_MDM4_2_FleetDriverDispatchPolicyAndVcts`

---

## 3. Operational Dispatch & Conditional VCTS Flow

```mermaid
sequenceDiagram
    participant Ops as Staff / Dispatcher
    participant Disp as DispatchController
    participant Cons as ShipmentConsolidationService
    participant Fleet as FleetDispatchService
    participant DB as PostgreSQL

    Ops->>Disp: POST /shipments/{id}/assign-fleet (DriverProfileId, VehicleFleetId)
    Disp->>Fleet: AssignFleetToShipmentAsync
    Fleet->>DB: Validate active Driver/Vehicle, facility/client scope & weight/volume/package capacity
    Fleet-->>Disp: AssignShipmentFleetResult

    Ops->>Disp: POST /shipments/{id}/evaluate-vcts
    Disp->>Fleet: EvaluateVctsReadinessAsync
    Fleet->>DB: Resolve origin country, DispatchPolicy, NP-DRI-VCTS & NP LegalEntity PAN
    Note over Fleet: Pre-connector only — no external DRI submission performed
    Fleet-->>Disp: VctsReadinessEvaluationResult

    Ops->>Disp: POST /confirm-dispatch
    Disp->>Cons: ConfirmDispatchAsync
    Cons->>Fleet: Enforce DispatchPolicy + Conditional VCTS readiness gate
    alt Missing required fleet or VCTS data
        Cons-->>Ops: 422 DomainException (e.g. VCTS_READINESS_MISSING_DATA)
    else Ready
        Cons->>DB: Transition Shipment -> Dispatched
        Cons-->>Ops: ConfirmDispatchCustodyResult
    end
```

---

## 4. API & Authorization Inventory

| Controller | Endpoints | Authorization / Scope |
|---|---|---|
| `FleetController` (`/api/v1/fleet`) | `GET/POST /drivers`, `POST /drivers/{id}/activate\|suspend\|retire`, `GET/POST /vehicles`, `POST /vehicles/{id}/activate\|maintenance\|suspend\|retire` | Staff-only management; `FleetDispatchAuthorization` enforces DB-authoritative `UserFacilityAssignments` & `ClientFacilityAccess`; global/unscoped mutations restricted to `SuperAdmin`. |
| `DispatchPoliciesController` (`/api/v1/dispatch-policies`) | `GET/POST /`, `POST /{id}/activate\|archive` | Staff-only; facility/client/country-scoped authorization. |
| `DispatchController` (`/api/v1/outbound/dispatch`) | `POST /shipments/{id}/assign-fleet`, `POST /shipments/{id}/evaluate-vcts`, `GET/POST /packages/{id}/tracking-shares`, `POST /tracking-shares/{shareId}/revoke` | Staff with dispatch/outbound access and facility/client scope checks. |
| `PublicTrackingController` (`/api/v1/public-tracking`) | `GET /{token}` (`[AllowAnonymous]`) | Token-bound read-only view returning masked recipient name/postal code and milestone timeline; fails closed on expired/revoked/exhausted tokens. |

---

## 5. Frontend Implementation

- **Admin Master Management:** `src/UI/Nexus3PLFrontend/src/pages/admin/FleetAndDispatchPolicyAdminPage.tsx` at `/app/admin/fleet` (Staff-guarded in `App.tsx` and `Sidebar.tsx`).
- **Dispatch & Courier Integration:** `src/UI/Nexus3PLFrontend/src/pages/transportation/DispatchAndCourierPage.tsx` (fleet assignment, VCTS readiness badge/evaluation, and per-package public tracking share creation/revocation).
- **Public Tracking View:** `src/UI/Nexus3PLFrontend/src/pages/transportation/PublicTrackingPage.tsx` at `/track/:token` (unauthenticated masked shipment tracking view).

---

## 6. Verification Evidence

| Check | Scope | Result |
|---|---|---|
| `.NET Unit & Security Regression Tests` (`tests/Warehouse3PL.UnitTests`) | Full suite including `Mdm42FleetDispatchVctsTests` | **1,575 / 1,575 passed** (0 failed, 0 skipped) |
| `Phase73PostgresCheck` (`PG-1`–`PG-129` in CI `rollback-retry`) | PostgreSQL 16 migrations + `Mdm42PostgresCheck` (`PG-129`) | **Passed** in CI Run `47787196564` |
| Frontend Production Build (`tsc --noEmit && vite build`) | Full TypeScript + Vite bundle | **Passed** |
| Frontend Vitest (`npx vitest run --maxWorkers=1`) | 17 test files including `fleet-dispatch-policies.test.tsx` | **137 / 137 passed** |
| Live Backend Playwright E2E (`MDM-2.6` + `mdm42-live-fleet.spec.ts`) | Live PostgreSQL 16 + Redis 7 + WebApi + Vite UI | **Passed** in CI Run `47787196564` |
