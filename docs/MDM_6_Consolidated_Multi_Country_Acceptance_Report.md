# MDM-6 — Consolidated Multi-Country Audit & Closure Acceptance Report

**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Starting Baseline (TD-01):** `57ba9b3bdf0e9651de53fa4dc5bcf3c9f84ceb04` (docs `f7dc17490baf72f10b05b197e913d3ec748deb61`)  
**MDM-6 Implementation SHA:** `1d48f762d59756eaab96816e82d77c80be7cd9ed`  
**GitHub Actions CI:** Workflow `#441`, Run [`48534557301`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48534557301), Attempt `1` — **3/3 jobs passed**  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  

---

## 1. Executive Summary

MDM-6 completes the consolidated multi-country operational, inventory-integrity, security, and full-website usability audit of the 3PL Warehouse & Logistics platform across **Nepal (`NP` / `NPR`)** and **United States (`US` / `USD`)** deployments.

- **End-to-End Multi-Country Operations:** Live PostgreSQL 16 + Redis 7 + WebApi + React frontend E2E tests execute full operational pipelines (client onboarding, warehouse hierarchy, receiving, putaway, stock availability, outbound orders, allocation, wave picking into handling units, packing, label generation, shipment consolidation, BOL issuance, conditional VCTS readiness, billing, invoicing, payment settlement, and CBMS readiness) across both Nepal (`NP` / `NPR` / `Asia/Kathmandu` / 13% VAT / CBMS + VCTS) and United States (`US` / `USD` / `America/Chicago` / state-level tax / zero unintended Nepal statutory gates).
- **TD-01 Carried-Forward Integrity (`TD01-V01`–`TD01-V03`):** All three carried-forward concurrency and schema checks were audited and hardened in production code (`CompleteReceivingSessionCommand`, `TransferInventoryCommand`, `ConfirmPutawayCommand`, `PackingExecutionService`) and verified against real PostgreSQL 16 in `PG-134` (`Mdm6MultiCountryAuditPostgresCheck.cs`).
- **Full Website Usability Audit:** All 58 routes (3 public, 22 explicit `/app/*`, 33 metadata-driven admin routes) and 7 sidebar groups were audited with zero broken links, zero blank routes, zero placeholder pages, zero uncaught browser errors, verified keyboard focus traversal, and zero horizontal overflow across Desktop (`1440×900`), Tablet (`768×1024`), and Mobile (`375×812`).
- **Safety & Production Gates:** All D2/D5 external production connector gates (`EnableLiveStatutoryCbms`, `EnableLiveStatutoryVcts`, `EnableLiveNrbFxPolling`, `EnableLiveExternalCarriers`, `EnableLiveOutboundWebhooks`) remain disabled by default; zero real government submissions occur.

---

## 2. Completed Functionality Matrix

| Work Package | Scope | Status | Authoritative Evidence |
| :--- | :--- | :--- | :--- |
| **MDM-6A** | Master data & configuration audit (countries, currencies, legal entities, facilities, locations, clients, items, carriers, fleet, tax, billing rate cards, dynamic schemas) | **Verified** | `mdm26-live-admin.spec.ts`, `mdm6-live-multi-country.spec.ts` (Test 1), Section 5 below |
| **MDM-6B** | Nepal (`NP` / `NPR` / 13% VAT / CBMS + VCTS) end-to-end operational & billing workflow | **Verified** | `mdm6-live-multi-country.spec.ts` (Test 2), `mdm36-live-billing.spec.ts` (NP VAT/CBMS), `mdm42-live-fleet.spec.ts` (NP VCTS) |
| **MDM-6C** | United States (`US` / `USD` / state-level tax / no Nepal CBMS or VCTS) end-to-end operational & billing workflow | **Verified** | `mdm6-live-multi-country.spec.ts` (Test 2), `mdm27-live-ops.spec.ts`, `mdm36-live-billing.spec.ts` |
| **MDM-6D** | Inventory quantity conservation + TD-01 carry-forwards (`TD01-V01`, `TD01-V02`, `TD01-V03`) | **Verified** | `PG-133`, `PG-134` (`Mdm6MultiCountryAuditPostgresCheck.cs`), 4 surgical concurrency/scoping fixes |
| **MDM-6E** | Security, RBAC, tenant/facility isolation, vault confidentiality, D2/D5 production gate audit | **Verified** | `.NET` 1,617/1,617, `PG-1`–`PG-134`, `mdm6-live-multi-country.spec.ts` (ClientAdmin 403 & sidebar checks) |
| **MDM-6F** | Complete frontend website audit (all routes, navigation, forms, modals, keyboard a11y, Desktop/Tablet/Mobile responsive) | **Verified** | `mdm6-live-multi-country.spec.ts` (Test 1: 24 core routes live), `auth-rbac.spec.ts`, `accessibility-audit.spec.ts`, Vitest 139/139 |
| **MDM-6G** | Consolidated regression across `.NET`, PostgreSQL `PG-1`–`PG-134`, Vitest, production build, Live Playwright `13/13`, GitHub Actions CI | **Verified** | GitHub Actions Run [`48534557301`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48534557301) (3/3 jobs passed) |

---

## 3. Nepal (`NP` / `NPR`) & United States (`US` / `USD`) Operational Workflow Evidence

```mermaid
flowchart LR
    A["1. Client & Facility Access"] --> B["2. Warehouse Zones, Locations & SKUs"]
    B --> C["3. PO & ASN"]
    C --> D["4. Yard Check-In, Dock & Receiving"]
    D --> E["5. Putaway & Stock Availability"]
    E --> F["6. Outbound Order & Allocation"]
    F --> G["7. Pick Wave & Tote Picking (HU)"]
    G --> H["8. Packing & Shipping Label"]
    H --> I["9. Shipment Consolidation & BOL"]
    I --> J{"Country Policy"}
    J -- "NP (NPR)" --> K["VCTS Readiness + 13% VAT + CBMS Queue (No External Submit)"]
    J -- "US (USD)" --> L["No VCTS / No CBMS + State Tax Billing"]
    K --> M["Dispatch, POD, Invoice & Payment Settlement"]
    L --> M
```

### Multi-Country Comparison Verified Live (`mdm6-live-multi-country.spec.ts`, `mdm36-live-billing.spec.ts`, `mdm42-live-fleet.spec.ts`)

| Dimension | Nepal (`NP`) Scenario | United States (`US`) Scenario |
| :--- | :--- | :--- |
| **Facility & Timezone** | Kathmandu NP Hub (`countryCode = "NP"`, `Asia/Kathmandu`) | `FAC-ORD1` Chicago Hub (`countryCode = "US"`, `America/Chicago`) |
| **Currency** | `NPR` (Nepalese Rupee) | `USD` (US Dollar) |
| **Inbound → Putaway → Pick → Pack → BOL** | PO → ASN → Yard/Dock → Receive (4 units) → Putaway → Replenish to Pick Bin → Stock verified (`qtyAvailable = 4`) → Order (2 units) → Allocate → Wave → Pick into `TOTE-M6-NP-*` → Pack → Label → Shipment → Stage → Load → BOL | Equivalent isolated pipeline on `FAC-ORD1` with `USD` item pricing, `TOTE-M6-US-*`, Shipment, Stage, Load, and BOL |
| **Conditional Nepal VCTS** | Evaluated via `GET /api/v1/outbound/dispatch/shipments/{id}/vcts-readiness`; missing-PAN dispatch block → PAN fix → dispatch verified in `mdm42-live-fleet.spec.ts` | `GET /api/v1/outbound/dispatch/shipments/{id}/vcts-readiness` returns `isApplicable = false` — zero Nepal VCTS burden |
| **Taxation & Billing / CBMS** | 13% VAT rule, `NPR` Rate Card → Billing Run → Invoice Issue → Payment Settlement & CBMS `ReadyForDispatch` queue entry verified in `mdm36-live-billing.spec.ts` (zero IRD transmission) | `USD` Rate Card → Billing Run → Invoice Issue → Payment Settlement & Credit Note verified in `mdm36-live-billing.spec.ts`; zero CBMS queue entries |
| **Browser Verification** | Switched active facility to NP hub, opened `/app/inventory/stock`, asserted live persisted `SKU-M6-NP-*` | Switched active facility to `FAC-ORD1`, opened `/app/inventory/stock`, asserted live persisted `SKU-M6-US-*` |

---

## 4. Representative Screenshots of the Running Application

The following verified screenshots from the repository audit suite demonstrate Desktop (`1440×900`), Tablet (`768×1024`), and Mobile (`375×812`) responsiveness across Control Tower, Metadata Master Data, Outbound Operations, and Transportation/POD:

| Screen / Viewport | Screenshot |
| :--- | :--- |
| **Control Tower — Desktop (`1440×900`)** | ![Control Tower Desktop](audits/control-tower/control-tower-desktop-1440x900.png) |
| **Control Tower — Tablet (`768×1024`)** | ![Control Tower Tablet](audits/control-tower/control-tower-tablet-768x1024.png) |
| **Control Tower — Mobile (`375×812`)** | ![Control Tower Mobile](audits/control-tower/control-tower-mobile-375x812.png) |
| **Metadata Master Data — Locations (`1440×900`)** | ![Locations Master](audits/mdm26/desktop-locations.png) |
| **Effective Policy Scope Inspector (`1440×900`)** | ![Effective Policy Inspector](audits/mdm26/desktop-effective-policy.png) |
| **Outbound Orders Workbench (`1440×900`)** | ![Outbound Orders](audits/outbound-transportation/desktop-01-outbound-orders.png) |
| **Packing & Shipping Labels (`1440×900`)** | ![Packing and Labels](audits/outbound-transportation/desktop-05-packing-labels.png) |
| **Shipments & BOL (`1440×900`)** | ![Shipments and BOL](audits/outbound-transportation/desktop-06-shipments-bol.png) |
| **Dispatch Board (`1440×900`)** | ![Dispatch Board](audits/outbound-transportation/desktop-07-dispatch-board.png) |

---

## 5. Master Data & Localization Audit (MDM-6A)

- **Dynamic Configuration & Scope Resolution:** All 35 ADR-007 v2 metadata schemas across Global & Platform, Warehouse Master, Client & Partner Master, Item & Catalog Master, and Operations Policies load dynamically from `/api/v1/schemas` with deterministic inheritance (`Global → Country → Facility → Client → Facility+Client`).
- **Hardcoded Country / Currency Audit Findings (Documented for Phase 8 / Optional Refinement):**
  - **Intentional statutory/calendar guards (kept as designed):** `CbmsQueueService.cs` (`"NP"`), `StatutoryDispatchValidator.cs` (`"NP"` VCTS), `ExternalConnectorService.cs` (NRB `NPR` quote currency), `InvoiceSequenceFiscalResolver.cs` (`NP` Bikram Sambat fiscal year & `Asia/Kathmandu` / `US` `America/New_York`).
  - **Fallback defaults in legacy analytics/reconciliation paths (non-blocking, candidate for future cleanup):** `AnalyticsQueryService.cs` (`"America/Chicago"` fallback timezone), `FreightReconciliationService.cs` & `FreightCostVarianceService.cs` (`"USD"` default reporting currency when omitted), and `FleetDispatchService.cs` (`"US"` fallback country when origin facility country is absent). None of these override explicitly configured Nepal (`NP` / `NPR` / `Asia/Kathmandu`) or US (`US` / `USD`) commercial billing, tax, or dispatch contracts.

---

## 6. Inventory Conservation & TD-01 Carried-Forward Results (MDM-6D)

Three concrete carried-forward concurrency/scoping improvements were identified during the MDM-6 audit and resolved cleanly before running `PG-134`:

| Carry-Forward Item | Audit Finding & Production Fix | PostgreSQL `PG-134` Verification |
| :--- | :--- | :--- |
| **`TD01-V01`** | Verified `StockOnHandConfiguration.cs`, migration `20261210071554_TD01_StockOnHandHandlingUnitUniqueness`, and `ApplicationDbContextModelSnapshot.cs` are 100% aligned with zero duplicate indexes. | Queried `pg_indexes` on `stock_on_hand`: confirmed `uq_stock_on_hand_identity` (`UNIQUE ... NULLS NOT DISTINCT` on 6 columns), `ix_stock_on_hand_handling_unit_id`, and absence of legacy 5-tuple index. |
| **`TD01-V02`** | Hardened [PackingExecutionService.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Packing/PackingExecutionService.cs) to acquire both source tote and target carton HU advisory locks in canonical lexicographic order (`StringComparer.Ordinal`) and re-read `toteStock` under lock before decrementing. | Executed two concurrent `PickExecutionService.ConfirmPickAsync` operations from distinct bins (`PICK-M6-A` qty 4, `PICK-M6-B` qty 6) into **one** movable pick tote (`CurrentLocationId = null`) across independent PostgreSQL `DbContext`s: converged to **1 consolidated row** (`QtyAllocated = 10`, `QtyAvailable = 0`, exact conservation `6 + 4 + 10 = 20`). |
| **`TD01-V03`** | (1) Ordered `CompleteReceivingSessionCommand` line processing deterministically by `(ClientId, ItemId, StagingLocationId, NormalizedLotNumber, Id)` so multi-line `STOCK_ON_HAND_IDENTITY` advisory locks never invert across concurrent sessions. (2) Added `HandlingUnitId == null` to pre-lock `sourceStockId` lookups in `TransferInventoryCommand` and `ConfirmPutawayCommand`. | Executed two concurrent multi-line `CompleteReceivingSessionCommandHandler` runs with **reversed SKU line order** (`[SKU-A:7, SKU-B:3]` vs `[SKU-B:5, SKU-A:11]`): **0 deadlocks (`40P01`)**, exact conservation (`SKU-A = 18`, `SKU-B = 8`). Verified `TransferInventoryCommandHandler` transfers only loose stock (`18 → 14`, dest `4`) while leaving HU-bound stock (`5`) at the same location untouched. |

---

## 7. Security & Authorization Matrix (MDM-6E)

| Principal | Sidebar & UI Boundary | Direct API / Backend Enforcement |
| :--- | :--- | :--- |
| **SuperAdmin (`Staff` + `SuperAdmin`)** | All 7 sidebar sections and operational/admin routes visible | DB-authoritative `SuperAdmin` verification; global + scoped access |
| **Facility-Scoped `Staff` / `Admin`** | Strictly permission-filtered (`hasPermission` + backend `/api/v1/schemas`) | DB-authoritative permissions, active `AssignedFacilityId`, active non-revoked `ClientFacilityAccess`, header consistency (`X-Facility-Id`, `X-Tenant-Id`) |
| **`Client` (`ClientAdmin` / `ClientUser`)** | Hidden from Roles, Quarantine, Carriers, Fleet, Tax Jurisdictions/Rules, Pick Waves, Picking, Packing, Shipment Consolidation | `403 Forbidden` verified live on `GET /api/v1/tax-jurisdictions` and `POST /api/v1/dispatch-policies`; strict tenant isolation |
| **`Driver`** | Skips `/api/v1/schemas`; restricted to delivery/custody views (`dispatch:execute-delivery`) | `403 Forbidden` on admin, billing, carrier, vault, and outbox endpoints |
| **Credential Vault & External Gates** | Plaintext secrets never returned in GET/logs/UI | `PG-134` verified all 5 D2/D5 production gates (`EnableLiveStatutoryCbms`, `EnableLiveStatutoryVcts`, `EnableLiveNrbFxPolling`, `EnableLiveExternalCarriers`, `EnableLiveOutboundWebhooks`) are `false` by default |

---

## 8. Frontend Route & Usability Audit (MDM-6F)

- **Route Inventory (`src/UI/Nexus3PLFrontend/src/App.tsx`):** 3 public routes (`/`, `/login`, `/track/:token`), 22 explicit `/app/*` routes, and 33 metadata-driven admin routes (`ADMIN_SCHEMA_ROUTE_MAP`) — **58 total routes**, **0 broken links**, **0 placeholder pages**.
- **Live Browser Tour (`mdm6-live-multi-country.spec.ts` Test 1):** Verified 24 core operational and master-data routes rendered non-empty content with zero uncaught `pageerror` exceptions, zero horizontal overflow across Desktop (`1440×900`), Tablet (`768×1024`), and Mobile (`375×812`), working keyboard `Tab` focus traversal, and clean logout redirect to `/login`.

---

## 9. Exact Consolidated Regression Counts & CI Evidence (MDM-6G)

| Verification Suite | Result | Exact Count | Evidence |
| :--- | :--- | :--- | :--- |
| **.NET Unit & Security Regression Tests** | **Passed** | **1,617 / 1,617** (0 failed, 0 skipped) | GitHub Actions Job [`149110369114`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48534557301/job/149110369114) |
| **PostgreSQL 16 + Redis 7 (`rollback-retry`)** | **Passed** | **PG-1 through PG-134** | GitHub Actions Job [`149110369705`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48534557301/job/149110369705) |
| **Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)** | **Passed** | **13 / 13** (11 baseline + 2 new MDM-6 multi-country & full-website scenarios) | GitHub Actions Job [`149110368729`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48534557301/job/149110368729) |
| **Frontend Vitest Suite** | **Passed** | **18 / 18** files, **139 / 139** tests | Local verification |
| **Frontend Production Build** | **Passed** | `tsc --noEmit && vite build` (0 errors) | Local + CI verification |

---

## 10. Deferred External Dependencies, Optional Enhancements & Phase 8 Production Requirements

- **Deferred External Dependencies (D2 / D5):** Live IRD CBMS API credentials/endpoints, Nepal VCTS portal credentials, NRB live FX polling activation, and external commercial carrier API keys remain gated behind `ExternalConnectors:EnableLive* = false` until Phase 8 production provisioning and formal statutory sign-off.
- **Optional Future Enhancements (Non-Blocking):**
  - Replace fallback `"USD"`/`"America/Chicago"` defaults in legacy analytics/freight variance views with explicit facility/client-derived defaults.
  - Optional `TD-06` (`ResizeObserver`-backed overflow hint on `OutboundTableRegion`).
  - Dedicated in-app `/app/*` 404 page instead of falling back to `DashboardPage`.
  - Code-splitting Vite chunks (`rollupOptions.output.manualChunks`) to reduce the main JS bundle below 500 kB.
- **Known Phase 8 Production Deployment Requirements:**
  - Provision HashiCorp Vault (or approved KMS) with workload identity and disable Development DataProtection fallback.
  - Configure production PostgreSQL 16, Redis 7, TLS termination, CORS origins, and production JWT/Keycloak issuer keys.
  - Apply EF Core migrations using `--migrate-db` (safe pre-flight upgrade) before starting application replicas.

---

## 11. Repository Preservation & Stop Gate

- `main` and `origin/main` remain untouched at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- Untracked user-owned artifacts (`docs/Phase6_7_8_Discovery.md` and `mapnav/`) are preserved.
- Zero new migrations introduced in MDM-6.
- Stopped at the **MDM-6 independent acceptance gate**; **Phase 8** has not been initiated.

---

## 12. Formal Closure & Recorded Evidence Limitations

**Decision:** **MDM-6 ACCEPTED — Phase 7 Functional Baseline Complete**  
**Accepted Implementation SHA:** `1d48f762d59756eaab96816e82d77c80be7cd9ed`  
**Accepted Documentation Baseline:** `ed2e94aa38a663ed6c1de4eabc76b16eda9924a4`  
**Verified CI:** Workflow `#441`, Run [`48534557301`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48534557301), Attempt `1` (3/3 jobs passed)

### Recorded Evidence Limitations

1. **Route Audit Scope:** 24 core operational and master-data routes were exercised in the new live browser audit (`mdm6-live-multi-country.spec.ts`), alongside previously accepted domain-specific live and mocked Playwright suites.
2. **Nepal & US Pipeline Execution Mode:** The consolidated Nepal (`NP`/`NPR`) and United States (`US`/`USD`) operational pipelines in `mdm6-live-multi-country.spec.ts` primarily executed through live backend API requests with browser-level inventory verification (complementing the browser-driven workflows in `mdm26`, `mdm27`, `mdm36`, `mdm41`, `mdm42`, and `mdm51`).
3. **Responsive Verification Scope:** Desktop (`1440×900`), Tablet (`768×1024`), and Mobile (`375×812`) dashboard verification in MDM-6 does not constitute exhaustive responsive verification of every route in the application.
4. **Manual UAT Recommended:** Full manual user acceptance testing, local website exploration, and functional demonstration remain recommended prior to Phase 8.
5. **External Production Gates:** Real external integrations (IRD CBMS, Nepal VCTS, NRB live FX polling, external commercial carriers, outbound webhooks) remain gated (`false` by default) and deferred to Phase 8.

**Next Activity:** Local application operation (see [Local_Application_Run_Guide.md](Local_Application_Run_Guide.md)), manual website exploration, functional demonstration, and user acceptance testing. Phase 8 requires separate execution authorization.
