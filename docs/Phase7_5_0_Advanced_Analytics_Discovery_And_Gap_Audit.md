# Phase 7.5.0 — Advanced Analytics & Decision Intelligence Discovery and Gap Audit

**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Accepted Implementation Baseline SHA:** `ea413f9c5b5fa7d76f2721c642d98642d366b127` (CI Workflow `#447`, Run `48728378102`, Attempt `1`, 3/3 passed)  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Stage Type:** Discovery & Gap Audit only (zero production code or database migration changes)  
**Formal Acceptance:** **ACCEPTED** (`6cc03df5dcf94263e274a56798de6980010f3f39`; P750-F01 through P750-F06 accepted as planning foundation; underlying implementation defects remain open until their respective implementation stages)

---

## 1. Executive Summary

An exhaustive read-only audit of the repository's backend domain entities, analytical services, background workers, Web API controllers, authorization handlers, unit/PostgreSQL test suites, `src/UI/Nexus3PLFrontend`, and standalone UI prototypes under `src/UI/` establishes four core findings:

1. **Backend Analytical Footprint (13 Controllers, 91 Actions / 97 Route Templates, 35+ Analytics Entities, 542 Unit Tests):**
   The backend implements Executive Control Tower, Workforce/Labor Productivity, Inventory Aging & Dead Stock, Space Utilization, Dynamic Spatial Warehouse Heatmaps, SKU Velocity & Multi-Window Trends, ABC Pareto Classification & Migration, Market-Basket Product Affinity Mining (Benjamini-Yekutieli FDR), ABC Slotting & 2D Geometric Packing with Multi-Factor Relocation Economics, Transportation & Carrier Scorecards, Delay Attribution, Claims Readiness, Freight Financial Reconciliation / Variance / Accessorial Leakage / Rate-Card Compliance, Client Profitability & Cost-to-Serve, Rule-Based Operational Monitoring & Alerts, and Advisory Labor & Carrier Decision Intelligence — plus 7 operational optimization engines (3D Cartonization, Serpentine Pick Routing, Pick Wave Generation, Directed Putaway, Forward-Pick Replenishment, Cross-Dock Matching, and Daily Storage Snapshots).
2. **Truthful Classification — Zero Trained ML/AI Models:**
   There are **zero** ML.NET, ONNX, neural network, ARIMA/Prophet, or trained machine-learning models in the codebase. Every capability is **Descriptive**, **Diagnostic**, **Classical Frequentist Statistics** (Product Affinity), or **Deterministic/Heuristic Prescriptive** (Slotting, Relocation, Labor Extrapolation, Carrier Ranking, 3D Cartonization, Serpentine Routing).
3. **Frontend Integration Gap (12 of 13 Controllers Lack Operational Analytics UI in `Nexus3PLFrontend`):**
   `Nexus3PLFrontend` currently wires only **3 of 7** `ControlTowerController` endpoints on `/app/dashboard`, plus 2 admin metadata CRUD policy pages (`SlottingPolicy` and `ProductAffinityPolicy`). **10 controllers** are completely unwired in `Nexus3PLFrontend`, **2 controllers** (`SlottingOptimizationController`, `ProductAffinityPoliciesController`) have admin policy CRUD only, and **3 standalone prototypes** under `src/UI/` (`InventoryHealthDashboard`, `SlottingOptimizationDashboard`, `TransportationDashboard`) are outside the enterprise shell (two lack authentication and use Tailwind CSS; `InventoryHealthDashboard` calls `/dashboard` instead of backend `/unified-dashboard`).
4. **Mandatory Pre-Dashboard Remediation & Interactive Tooling Finding:**
   - **Security Foundation (`P750-F01` → Phase 7.5.1A):** 8 Tier-3 controllers rely on claim-only checks, 5 `AnalyticsProjectionService` write endpoints lack tenant/facility checks, `POST sku-velocity/movement-events` uses read-only `inventory:view`, `RelocationRecommendationService` throws `UnauthorizedAccessException` and skips null-client tenant checks, and Tier-2 `TransportationAnalyticsAuthorization` does not re-verify live DB user status/role/permission revocation.
   - **Multi-Country MDM Correctness (`P750-F02`):** Hardcoded `"America/Chicago"` timezone, UTC-only day bucketing, `CarrierContractualSlaPolicy` ignoring `CutoffTimeZone` and hardcoding Sat/Sun weekends, USD-locked Freight Variance/Reconciliation and Slotting/Relocation economics, and missing wage currency on `DailyWorkerProductivitySummary`.
   - **Truthful Outputs & Calculation Lifecycle (`P750-F04`, `P750-F05`):** Stubbed `PackingDelays`/`DispatchDelays`, hardcoded `hasValuation = false` in `ClaimsReadinessService`, hardcoded `isSeasonal = false` in batch velocity, hardcoded `10m` unit-cost fallback, fixed 480m shift/30m break assumptions, and zero Hangfire recurring analytics jobs registered.
   - **Visual Studio Interactive Finding (`P750-F06` / `VS-F04-R01`):** Interactive user testing revealed `Nexus 3PL — Full Stack` and `Nexus 3PL — Backend Only` did not appear in Visual Studio 2026's startup dropdown due to a `.slnLaunch` JSON root-schema mismatch (see Section 7).

---

## 2. Backend Capability & Algorithm Inventory

### 2.1 Domain Persistence Footprint
- **`src/Core/Warehouse3PL.Domain/Entities/Analytics/` (35 entities):**
  - *Projection & Replay:* `ProjectionCheckpoint`, `AnalyticsEventDeduplicationRecord`, `AnalyticsIngestionJournal` (`pg_advisory_xact_lock(63880001)` + SHA-256 payload hashing + SuperAdmin `RestoreJournalAsync`)
  - *Control Tower:* `DailyFacilityProductivitySummary`, `HourlyFacilityThroughputSnapshot`, `FacilityDockYardSnapshot`, `DailyInventoryUtilizationSnapshot`
  - *Workforce:* `LaborStandardProfile`, `WorkerTaskExecutionLog`, `WorkerIdleIntervalRecord`, `DailyWorkerProductivitySummary`
  - *Inventory Health / Space / Velocity / ABC:* `InventoryAgingPolicy`, `DailyInventoryAgingSnapshot`, `DailyLocationSpaceUtilizationRecord`, `InventoryMovementEventLog`, `SkuVelocityClassificationRecord`, `AbcClassificationPolicy`, `AbcClassificationScopeVersion`
  - *Affinity & Slotting:* `ProductAffinityPolicy`, `ProductAffinityPair`, `ProductAffinityCluster`, `ProductAffinityClusterMember`, `SlottingPolicy`, `SlottingRecommendationBatch`, `SlottingRecommendation`, `VirtualPlacement`
  - *Transportation, Profitability & Monitoring:* `CarrierContractualSlaPolicy`, `CarrierSlaComplianceRecord`, `DailyCarrierPerformanceRecord`, `LaneTransitSummary`, `CarrierExceptionSummary`, `CarrierFreightCostSummary`, `CarrierLostShipmentAlert`, `DailyClientProfitabilitySummary`, `MonitoringRule`, `MonitoringAlert`
- **Relevant Billing/Freight Entities (`Entities/Billing/`):** `DailyInventorySnapshot`, `DailyInventorySnapshotRecord`, `StorageBillingPolicy`, `ShipmentFreightMarginRecord`, `CarrierCostRecord`, `CarrierAccessorialCharge`, `CarrierCostAdjustment`, `CarrierRateAgreement`, `CarrierRateTier`, `ClientFreightAgreement`, `ClientAccessorialRule`.

### 2.2 Complete Controller Inventory (13 Controllers, 91 Actions / 97 Route Templates)

| # | Controller | Base Route | Actions | Current Auth Tier | Operational UI in `Nexus3PLFrontend` |
| :---: | :--- | :--- | :---: | :--- | :--- |
| 1 | `ControlTowerController` | `api/v1/control-tower` | 7 | Tier 3 (Claim-only) | Partial (`/app/dashboard`: 3/7 wired) |
| 2 | `WorkforceAnalyticsController` | `api/v1/analytics/workforce` | 7 | Tier 3 (+ unscoped `POST standards`) | None |
| 3 | `InventoryAgingAnalyticsController` | `api/v1/analytics/inventory-aging` | 6 | Tier 3 (+ unscoped `POST policy`) | None |
| 4 | `SpaceUtilizationAnalyticsController` | `api/v1/analytics/space-utilization` | 3 | Tier 3 (Claim-only) | None |
| 5 | `SkuVelocityAnalyticsController` | `api/v1/analytics/sku-velocity` | 6 | Tier 3 (`POST movement-events` unscoped + `inventory:view`) | None |
| 6 | `AbcClassificationAnalyticsController` | `api/v1/analytics/abc-classification` | 7 | Tier 3 (+ 2 unscoped `POST` writes) | None |
| 7 | `InventoryHealthAnalyticsController` | `api/v1/analytics/inventory-health` | 7 | Tier 3 (Claim-only) | None *(unwired prototype under `src/UI/InventoryHealthDashboard`)* |
| 8 | `SlottingOptimizationController` | `api/v1/analytics/slotting` | 19 | Mixed: Tier 1 (7 policy CRUD) / Tier 3 (12 simulation/relocation) | Policy CRUD only *(unwired prototype under `src/UI/SlottingOptimizationDashboard`)* |
| 9 | `ProductAffinityPoliciesController` | `api/v1/analytics/affinity-policies` | 6 | Tier 1 (DB-authoritative) | Policy CRUD only *(no pair/cluster query or mining endpoint yet)* |
| 10 | `TransportationAnalyticsController` | `api/v1/analytics/transportation` | 11 | Tier 2 (Hybrid claim + DB `ClientFacilityAccesses`) | None *(standalone micro-app under `src/UI/TransportationDashboard`)* |
| 11 | `ProfitabilityIntelligenceController` | `api/v1/analytics/profitability` | 2 | Tier 2 (Hybrid) | None |
| 12 | `DecisionIntelligenceController` | `api/v1/analytics/decisions` | 2 | Tier 2 (Hybrid; Labor Staff-only) | None |
| 13 | `MonitoringController` | `api/v1/analytics/monitoring` | 8 | Tier 2 (Hybrid + PG advisory lock) | None |
| | **Total** | | **91** | **13 Tier 1 · 23 Tier 2 · 55 Tier 3** | **1 partial · 2 policy CRUD only · 10 none** |

---

## 3. Authorization & Multi-Country MDM Audit

### 3.1 Authorization Gaps (`P750-F01`)
- **Tier 3 (55 actions across 8 controllers):** Rely solely on JWT claims in `AnalyticsQueryService` / `SlottingOptimizationService` / `RelocationRecommendationService`. Lack live DB `ClientFacilityAccesses` verification, live DB user active/revoked checks, and explicit `UserType.Driver` rejection (`ValidateInternalStaffOnly` only checks `TenantId.HasValue`).
- **5 Unscoped Write Endpoints:** `POST workforce/standards`, `POST inventory-aging/policy`, `POST sku-velocity/movement-events`, `POST abc-classification/policy`, and `POST abc-classification/facility/{id}/calculate-batch` invoke `AnalyticsProjectionService` without tenant/facility authorization.
- **Read/Write Permission Misalignment:** `POST /api/v1/analytics/sku-velocity/movement-events` is guarded by read-only `[HasPermission("inventory:view")]`. Requires a dedicated ingestion permission (`Permissions.Analytics.SkuVelocityIngest` = `analytics:sku-velocity:ingest`) separated from internal/background operational ingestion.
- **Relocation Recommendation Authorization:** `RelocationRecommendationService` throws `UnauthorizedAccessException` (mapping inconsistently vs `ForbiddenException` HTTP `403`) and skips tenant enforcement when `clientId == null`.
- **Tier 2 Hardening (23 actions across 4 controllers):** `TransportationAnalyticsAuthorization` verifies `ClientFacilityAccesses` and rejects Drivers, but reads user status/roles/permissions from JWT claims rather than live DB state — must be upgraded to verify live DB user status, roles, and permissions.
- **Unused Permission Key:** `Permissions.Analytics.WorkforceSelfView` (`analytics:workforce:self-view`) is defined in `Permissions.cs` (22 keys total) but not referenced by `WorkforceAnalyticsController`.

### 3.2 Multi-Country MDM & Calculation Gaps (`P750-F02` & `P750-F05`)
- **Timezone & Date Boundaries:** `AnalyticsQueryService.cs:701` hardcodes `FacilityTimezone = "America/Chicago"`; all daily/hourly projections bucket by UTC date (`timestampUtc.Date`) rather than facility-local date.
- **Working Calendar & Holidays:** `CarrierContractualSlaPolicy.CalculateCommittedDeliveryDate` (`L117-148`) ignores `CutoffTimeZone` (evaluates in UTC) and hardcodes Saturday/Sunday weekends instead of using `IWorkingCalendarService` and `HolidayCalendar` (breaking Nepal's Saturday-only weekend and country holidays).
- **Currency & Cost Provenance:**
  - `FreightCostVarianceService`, `FreightReconciliationService`, and `CarrierFreightCostSummary` hardcode `"USD"` normalization (failing or distorting NPR/non-USD tenants).
  - `SlottingPolicy` / `SlottingOptimizationService` / `RelocationRecommendationService` hardcode `*Usd` economic parameters (`LaborHourlyRateUsd = 25.00`, etc.).
  - `DailyWorkerProductivitySummary` has no `Currency` column for wage costing and assumes fixed `480m` shift / `30m` break.
  - `DailyInventoryAgingSnapshot`, `InventoryAgingPolicy`, and `DailyClientProfitabilitySummary` default `Currency = "USD"`; cross-client facility aging/ABC rollups sum values without FX conversion.
  - `AnalyticsProjectionService` uses hardcoded fallback unit cost `10m` when catalog `UnitPrice` and movement `UnitCost` are `0`.
- **Stubbed / Incomplete Metrics:**
  - `GetFacilityBottlenecksAsync` (`AnalyticsQueryService.cs:531-594`) stubs `PackingDelays` and `DispatchDelays` as `Normal` / `0`.
  - `ClaimsReadinessService.AssessShipmentClaimsReadinessAsync` (`L81`) hardcodes `bool hasValuation = false`, preventing DB-backed claims from reaching `ReadyForReview`.
  - `CalculateSkuVelocityAsyncCore` (`L1454`) hardcodes `isSeasonal = false` (only `GetSkuVelocityMultiWindowComparisonAsync` evaluates the seasonal heuristic).
- **Background Scheduling (`P750-F04`):** Zero Hangfire recurring jobs are registered for snapshots, ABC, slotting, affinity, or billing; only `MonitoringEvaluationWorker` exists (`Monitoring:Enabled = false` by default).

---

## 4. Frontend & Standalone UI Integration Audit

| Directory | Stack & Auth | Reusable Assets | Concrete Gaps |
| :--- | :--- | :--- | :--- |
| `src/UI/Nexus3PLFrontend/` | React 19.2, Vite 7.2, TS 5.9, `lucide-react`, pure CSS tokens (`tokens.css`, `dashboard.css`), **zero charting library**; live `apiClient` + RBAC | `ControlTowerHeader`, `KpiMetricsGrid`, `BottlenecksCard`, `WorkQueuesSection`, `Modal`, `DynamicEntityPage`, `PermissionGuard` | Only `/app/dashboard` (3/7 Control Tower endpoints) + 2 policy CRUD routes; no date-range or client filter on dashboard |
| `src/UI/InventoryHealthDashboard/` | React + Tailwind, **no `package.json`**, unauthenticated raw `fetch` | `WarehouseSpatialViewer.tsx` SVG grid, layer controls, legend, hotspots, tooltip | Broken route (`/dashboard` vs backend `/unified-dashboard`); Tailwind incompatible with `tokens.css`; no auth/RBAC |
| `src/UI/SlottingOptimizationDashboard/` | React + Tailwind dark mode, **no `package.json`**, unauthenticated raw `fetch` | Prioritized table, detail modal, batch approval bar, KPI cards | Dark Tailwind incompatible with Sneat + Logistics Fusion tokens; no auth/RBAC |
| `src/UI/TransportationDashboard/` | Standalone Vite + React 19 micro-app (**own `package.json` & 4 Vitest suites**), in-memory Bearer token | `ReportView.tsx`, `useReport.ts`, `transportationApi.ts`, `types/transportation.ts` (all 11 endpoints, `"Not available"` null handling, 15-sig-digit formatting) | Isolated outside `Nexus3PLFrontend` shell/RBAC/router; must be consolidated into `Nexus3PLFrontend` in Phase 7.5.4 |

---

## 5. Comprehensive End-to-End Capability Matrix

| Algorithm / Capability | Category | Backend Implementation | API Route(s) | Existing UI | Required UI (`Nexus3PLFrontend`) | RBAC Permission(s) | Test Coverage | Key Gaps | Target Phase |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Consolidated Analytics Security Foundation** | Security / AuthN / AuthZ | New DB-authoritative `AnalyticsAuthorization` + hardened `TransportationAnalyticsAuthorization` | All 13 analytics controllers (91 actions) | N/A | Consistent `401`/`403`/`404` & `PermissionGuard` across all routes | All 22 `Permissions.Analytics.*` + new `analytics:sku-velocity:ingest` | New `.NET` + `PG-135` security suite | Tier-3 claim-only checks, 5 unscoped writes, `inventory:view` on movement ingest, Tier-2 stale JWT claims | **7.5.1A** |
| **ABC Pareto & Migration** | Descriptive / Diagnostic | `AnalyticsProjectionService`, `AnalyticsQueryService` | `/api/v1/analytics/abc-classification/*` (7) | None | Inventory Intelligence → ABC tab (Pareto curve, ranked table, version migration, batch run) | `analytics:inventory-health:view`, `analytics:abc-policy:manage` | 28 `.NET` | No UI; Tier 3 auth; unscoped writes; hardcoded `10m` cost fallback; cross-currency rollup risk | **7.5.1A / 7.5.1B** |
| **SKU Velocity & Multi-Window Trends** | Descriptive / Diagnostic | `AnalyticsProjectionService`, `AnalyticsQueryService` | `/api/v1/analytics/sku-velocity/*` (6) | None | Inventory Intelligence → Velocity tab (30/90/180/365d trends, turnover, zone velocity) | `analytics:inventory-health:view`, `analytics:sku-velocity:ingest` | 21 `.NET` | No UI; `inventory:view` on write; batch `isSeasonal=false` | **7.5.1A / 7.5.1B** |
| **Inventory Aging & Dead Stock** | Descriptive / Diagnostic | `AnalyticsProjectionService`, `AnalyticsQueryService` | `/api/v1/analytics/inventory-aging/*` (6) | None | Inventory Intelligence → Aging & Dead Stock tab (buckets, lot expiry, policy editor) | `analytics:inventory-health:view`, `analytics:inventory-aging:manage` | 12 `.NET` | No UI; Tier 3 auth; unscoped policy upsert; USD default | **7.5.1A / 7.5.1B** |
| **Unified Inventory Health & Spatial Heatmap** | Descriptive / Diagnostic | `AnalyticsQueryService` | `/api/v1/analytics/inventory-health/*` (7) | Standalone `InventoryHealthDashboard` (broken route, no auth) | Inventory Intelligence → Spatial Heatmap tab (integrated SVG grid, layers, hotspots, zone rollups) | `analytics:inventory-health:view` | 32 `.NET` | Prototype route `/dashboard` vs `/unified-dashboard`; unauthenticated; Tier 3 auth | **7.5.1A / 7.5.1B** |
| **Space Utilization & Over-Capacity** | Descriptive / Diagnostic | `AnalyticsProjectionService`, `AnalyticsQueryService` | `/api/v1/analytics/space-utilization/*` (3) | None | Space, Slotting & Affinity → Space Utilization tab | `analytics:warehouse-heatmap:view` | 10 `.NET` | No UI; Tier 3 auth | **7.5.1A / 7.5.2** |
| **Slotting Optimization & Relocation Plans** | Prescriptive (Deterministic Heuristic) | `SlottingOptimizationService`, `GeometricOccupancyEngine`, `RelocationRecommendationService` | `/api/v1/analytics/slotting/*` (19) | Standalone `SlottingOptimizationDashboard` + policy CRUD | Space, Slotting & Affinity → Slotting & Relocations tab (simulate, prioritize, inspect, review/approve/cancel) | `analytics:slotting:view`, `analytics:slotting:manage` | 133 `.NET` | Prototype dark Tailwind & unauthenticated; USD-locked labor/savings; `UnauthorizedAccessException` | **7.5.1A / 7.5.2** |
| **Product Affinity Mining & Co-Location** | Diagnostic (Frequentist Stats, BY-FDR) | `ProductAffinityMiningService` | Policy CRUD (6) + **new** pairs/clusters query & mine endpoints | Metadata policy CRUD (`/app/admin/policies/affinity`) | Space, Slotting & Affinity → Product Affinity tab (pairs, clusters, Support/Confidence/Lift/p-value, BY-FDR notice, manual mine) | `analytics:slotting:view`, `analytics:slotting:manage` | 40 `.NET` | Missing HTTP query/mine endpoints (mandatory addition in Phase 7.5.2) | **7.5.2** |
| **Workforce & Labor Productivity + Costing** | Descriptive / Diagnostic | `AnalyticsProjectionService`, `AnalyticsQueryService` | `/api/v1/analytics/workforce/*` (7) | None | Workforce Analytics page (facility/worker KPIs, task logs, idle intervals, standards, cost analysis) | `analytics:workforce:view`, `analytics:workforce:self-view`, `analytics:workforce:manage-standards`, `analytics:workforce:cost-view` | 26 `.NET` | No UI; Tier 3 auth; unscoped standards write; missing wage currency; fixed 480m/30m shift | **7.5.1A / 7.5.3** |
| **Transportation, Scorecards, Claims & Freight** | Descriptive / Diagnostic | `CarrierScorecardService`, `DelayAttributionService`, `ClaimsReadinessService`, `FreightReconciliationService`, `FreightCostVarianceService` | `/api/v1/analytics/transportation/*` (11) | Standalone `TransportationDashboard` (4 Vitest files) | Transportation & Carrier Analytics page (Scorecards, Percentile Range Chart `P50/P75/P90/P95`, Exceptions, Claims, Freight Variance/Margin/Accessorials/Discrepancies/Compliance) | `analytics:transportation:view`, `analytics:transportation:claims:view`, `analytics:transportation:financial:view` | 154 `.NET` + 4 standalone Vitest | Isolated micro-app; USD-locked freight; `hasValuation=false`; SLA Sat/Sun & UTC cutoff | **7.5.1A / 7.5.4** |
| **Profitability & Cost-to-Serve** | Descriptive / Diagnostic | `ProfitabilityIntelligenceService` | `/api/v1/analytics/profitability/*` (2) | None | Profitability & Cost-to-Serve page (strict per-currency cards, prior-period delta, shipment drill-down) | `analytics:profitability:view` | 4 `.NET` + PG benchmark | No UI; Tier 2 live-DB check; UTC date bucketing | **7.5.1A / 7.5.5** |
| **Intelligent Monitoring & Alerts** | Diagnostic (Threshold Engine) | `MonitoringService`, `MonitoringEvaluationWorker` | `/api/v1/analytics/monitoring/*` (8) | None | Monitoring & Alerts page (rules CRUD, toggle, evaluate, alerts acknowledge/resolve, staleness) | `analytics:monitoring:view`, `analytics:monitoring:manage` | 4 `.NET` + PG lock check | No UI; worker disabled by default; USD-only freight variance metric | **7.5.1A / 7.5.6** |
| **Decision Intelligence & Control Tower Completion** | Diagnostic / Advisory Heuristic | `DecisionIntelligenceService`, `AnalyticsQueryService` | `/api/v1/analytics/decisions/*` (2) + `/api/v1/control-tower/*` (4 unwired endpoints) | Control Tower (3/7 wired) | Decision Intelligence page (Staff-only Labor extrapolation, Carrier ranking + unranked evidence) + Control Tower Hourly Pacing / SLA / Multi-Facility | `analytics:decisions:labor:view`, `analytics:decisions:transportation:view`, `analytics:control-tower:view`, `analytics:productivity:view`, `analytics:sla:view`, `analytics:multi-facility:view` | 18 `.NET` + 9 Vitest | 4/7 Control Tower endpoints unwired; hardcoded `America/Chicago`; Packing/Dispatch stubs | **7.5.1A / 7.5.7** |

---

## 6. Test Coverage & Verification Baseline

- **Backend Unit/Integration (`tests/Warehouse3PL.UnitTests/Analytics/`):** 36 files, **542** test methods (`524 [Fact]` + `18 [Theory]`), part of the **1,627/1,627** passing `.NET` baseline.
- **PostgreSQL Verification (`tests/verification/`):**
  - `Phase73PostgresCheck` (`PG-1`–`PG-134`): covers `MultiFacilityView` operational isolation (`Mdm02PostgresCheck`) and MDM-2.4 policy masters (`Mdm24PostgresCheck`), but has **zero** `PG-*` checks for the 13 analytics controllers.
  - `Phase6GovernanceCheck`: live PG migration, 4-context `MonitoringService.EvaluateAsync` lock dedup, journal replay, and profitability benchmark.
  - `FreightMigrationCheck`: live PG freight migration verification.
- **Frontend Tests:** `src/test/control-tower.test.tsx` (9 Vitest tests) + mocked/live Playwright Control Tower coverage; 4 isolated Vitest suites in `src/UI/TransportationDashboard/`.

---

## 7. Observed Visual Studio Interactive Tooling Defect (`P750-F06` / `VS-F04-R01`)

- **Defect ID:** `VS-F04-R01 — Shared Startup Profile Registration`
- **Observation:** During interactive Visual Studio 2026 testing, `Nexus 3PL — Full Stack` and `Nexus 3PL — Backend Only` did not appear in the Visual Studio startup profile dropdown.
- **Verified Root Cause:** Comparing committed `Warehouse3PL.slnLaunch` against the file generated directly by Visual Studio 2026 (`Warehouse3PL.slnLaunch.user`) shows that Visual Studio 2026 expects a **top-level JSON array** (`[ { "Name": "...", "Projects": [ { "Path": "...", "Action": "Start", "DebugTarget": "..." } ] } ]`), whereas the committed `Warehouse3PL.slnLaunch` wrapped the profiles in an object (`{ "Version": "1.0", "Profiles": [ ... ] }`).
- **Preservation & Remediation Disposition:** Existing user-owned unstaged local changes to `Warehouse3PL.slnx` and `Warehouse3PL.slnLaunch` are preserved untouched and excluded from Phase 7.5.0 commits. Resolving `VS-F04-R01` requires a separate, narrowly scoped tooling correction updating `Warehouse3PL.slnLaunch` to the top-level JSON array schema followed by interactive Visual Studio 2026 UAT (opening `Warehouse3PL.slnx`, verifying both profiles in the dropdown, `F5`/`Ctrl+F5`, login, breakpoints, HMR, Stop/Restart, and Backend-Only Swagger). Unconditional Visual Studio GUI acceptance is **not** claimed until that interactive UAT passes.
