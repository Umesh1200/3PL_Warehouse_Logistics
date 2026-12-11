# Phase 7.5 — Advanced Analytics & Decision Intelligence Pre-Implementation Specification

**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Baseline SHA:** `ea413f9c5b5fa7d76f2721c642d98642d366b127`  
**Companion Discovery Audit:** [Phase7_5_0_Advanced_Analytics_Discovery_And_Gap_Audit.md](Phase7_5_0_Advanced_Analytics_Discovery_And_Gap_Audit.md)  
**Stage Type:** Pre-Implementation Specification only (Phase 7.5.1 implementation requires separate authorization)

---

## 1. Architectural Principles & Non-Negotiable Constraints

1. **Single Enterprise Frontend Shell (`src/UI/Nexus3PLFrontend`):**
   All analytics dashboards must live inside `Nexus3PLFrontend` using the existing `AppShell`, `Sidebar`, `Header`, `FacilityContext`, `AuthContext`, `PermissionGuard`, `apiClient` (Bearer token + refresh + `X-Facility-Id`), and `tokens.css` / `dashboard.css` design tokens. Do **not** add Tailwind CSS or maintain parallel standalone micro-apps; migrate reusable domain logic/types from `src/UI/TransportationDashboard`, `src/UI/InventoryHealthDashboard`, and `src/UI/SlottingOptimizationDashboard` into `Nexus3PLFrontend` cleanly.
2. **Zero Unnecessary Charting Dependencies:**
   Build a compact, accessible, reusable pure-SVG/CSS analytics visualization kit (`src/components/analytics/`: `AnalyticsFilterBar`, `CurrencyPartitionCard`, `HorizontalBarChart`, `ParetoCurveSvg`, `PercentileBoxPlotSvg`, `SpatialGridHeatmapSvg`, `FreshnessBadge`, `AdvisoryNoticeBanner`) using `tokens.css` semantic variables. This keeps the bundle lean and WCAG 2.2 AA compliant without introducing heavy third-party charting libraries.
3. **Truthful Analytical Labeling (No Fabricated AI/ML):**
   - Never label deterministic calculations, historical throughput extrapolation, threshold rules, or multi-criteria heuristics as "AI", "Machine Learning", or "Trained Predictive Models".
   - Display explicit methodology badges (e.g., *Descriptive Snapshot*, *Historical Throughput Extrapolation*, *Deterministic Heuristic*, *Threshold Rule Engine*, *Frequentist Statistical Mining*).
   - Display null denominators and insufficient samples (`SampleSize < 30`) explicitly as `"Not available"` / `"Insufficient Evidence"` — never coerce nulls to `0` or `0%`.
4. **Strict Multi-Currency & Multi-Country Discipline:**
   - Never sum monetary values across currencies (`NPR` + `USD`). Render per-currency partition tabs/cards (`CurrencyPartitionCard`).
   - Display `asOfUtc` formatted in the active facility's authoritative `Facility.Timezone` (`Asia/Kathmandu` for `NP`, `America/Chicago` for `US`, etc.), alongside UTC tooltip provenance.
   - Explicitly annotate USD-normalized freight/slotting metrics with `"USD (normalized)"` until optional multi-currency normalization is implemented.
5. **Advisory-Only Recommendations & Authoritative Backend Data:**
   - Zero hardcoded/fabricated production metrics. Every card, chart, and table binds strictly to authoritative backend APIs.
   - Slotting relocations, labor advice, and carrier rankings remain **advisory**; operational mutations occur only through existing authorized endpoints (e.g., `slotting:manage` batch submit/approve/cancel, `monitoring:manage` rule/alert transitions).

---

## 2. System & Navigation Architecture

```mermaid
flowchart TD
    Shell["Nexus3PLFrontend AppShell (AuthContext + FacilityContext + apiClient)"]
    Shell --> CT["/app/dashboard — Control Tower (Preserved + Enhanced)"]
    Shell --> INV["/app/analytics/inventory — Inventory Intelligence (7.5.1)"]
    Shell --> SLOT["/app/analytics/slotting — Space & Slotting Optimization (7.5.2)"]
    Shell --> WF["/app/analytics/workforce — Workforce Analytics (7.5.3)"]
    Shell --> TR["/app/analytics/transportation — Transportation & Carrier Analytics (7.5.4)"]
    Shell --> PROF["/app/analytics/profitability — Profitability & Cost-to-Serve (7.5.5)"]
    Shell --> MON["/app/analytics/monitoring — Intelligent Monitoring & Alerts (7.5.6)"]
    Shell --> DEC["/app/analytics/decisions — Decision Intelligence Advisory (7.5.7)"]

    INV --> API1["/api/v1/analytics/{inventory-health,abc-classification,sku-velocity,inventory-aging}"]
    SLOT --> API2["/api/v1/analytics/{space-utilization,slotting}"]
    WF --> API3["/api/v1/analytics/workforce"]
    TR --> API4["/api/v1/analytics/transportation"]
    PROF --> API5["/api/v1/analytics/profitability"]
    MON --> API6["/api/v1/analytics/monitoring"]
    DEC --> API7["/api/v1/analytics/decisions"]
```

### Sidebar Grouping (`INTELLIGENCE & OVERSIGHT` in `Sidebar.tsx`)
| Order | Label | Route | Required Permission(s) | Allowed UserTypes |
| :---: | :--- | :--- | :--- | :--- |
| 1 | Control Tower *(existing)* | `/app/dashboard` | `analytics:control-tower:view` | `Staff`, `Client` |
| 2 | Inventory Intelligence | `/app/analytics/inventory` | `analytics:inventory-health:view` | `Staff`, `Client` |
| 3 | Space & Slotting | `/app/analytics/slotting` | `analytics:warehouse-heatmap:view` OR `analytics:slotting:view` | `Staff` |
| 4 | Workforce Analytics | `/app/analytics/workforce` | `analytics:workforce:view` | `Staff` |
| 5 | Transportation Analytics | `/app/analytics/transportation` | `analytics:transportation:view` OR `analytics:transportation:claims:view` OR `analytics:transportation:financial:view` | `Staff`, `Client` |
| 6 | Profitability & Cost-to-Serve | `/app/analytics/profitability` | `analytics:profitability:view` | `Staff`, `Client` |
| 7 | Monitoring & Alerts | `/app/analytics/monitoring` | `analytics:monitoring:view` | `Staff`, `Client` |
| 8 | Decision Intelligence | `/app/analytics/decisions` | `analytics:decisions:labor:view` OR `analytics:decisions:transportation:view` | `Staff`, `Client` *(Labor tab Staff-only)* |

*(Drivers remain completely excluded from all `INTELLIGENCE & OVERSIGHT` analytics routes.)*

---

## 3. Mandatory Backend Pre-Flight Hardening (Prerequisites)

Before exposing Tier-3 analytics endpoints in the enterprise UI, execute the following bounded backend hardening (zero schema migrations required):

1. **Upgrade Tier-3 Analytics Authorization (in Phase 7.5.1 / 7.5.2 / 7.5.3 as each domain is wired):**
   - Introduce a shared DB-authoritative `AnalyticsAuthorization` helper (reusing `PartnerMasterAuthorization.VerifyAuthenticatedCallerAsync` + active `ClientFacilityAccesses` + explicit `UserType.Driver` rejection + `X-Facility-Id`/`X-Tenant-Id` consistency).
   - Enforce scope validation on all 5 currently unscoped `AnalyticsProjectionService` write endpoints (`POST workforce/standards`, `POST inventory-aging/policy`, `POST sku-velocity/movement-events`, `POST abc-classification/policy`, `POST abc-classification/facility/{id}/calculate-batch`).
   - Change `POST /api/v1/analytics/sku-velocity/movement-events` from read-only `inventory:view` to an authorized write/analytics permission (`analytics:inventory-aging:manage` or `analytics:abc-policy:manage` / `inventory:adjust`).
   - Fix `RelocationRecommendationService` to throw `ForbiddenException` (HTTP `403`) instead of `UnauthorizedAccessException` and enforce tenant scope when `clientId == null`.
2. **Fix Hardcoded `FacilityTimezone`:**
   - Update `AnalyticsQueryService.cs:701` (`GetExecutiveOverviewAsync`) to load `Facility.Timezone` from the database instead of `"America/Chicago"`.

---

## 4. Enterprise Analytics UX Specifications

All dashboards share a uniform shell contract:
- **Header & Freshness:** Active facility badge, local timezone timestamp (`asOfUtc`), manual refresh button, and `AdvisoryNoticeBanner` where applicable.
- **States:** Skeleton loading cards/tables, informative empty states ("No snapshots recorded for the selected window"), and inline error alert with one-click **Retry** (never blank pages).
- **Responsiveness:** Zero horizontal overflow at `1440×900`, `1024×768`, `768×1024`, and `375×812` (`44×44px` touch targets, horizontally scrollable `.table-responsive` data tables).
- **Accessibility:** Full keyboard `Tab`/arrow navigation on tabs, filters, and modals; `aria-live="polite"` status updates; WCAG 2.2 AA contrast.

### 4.1 Phase 7.5.1 — Inventory Intelligence (`/app/analytics/inventory`)
- **Tabs:** `Overview & Spatial Heatmap`, `ABC Pareto & Migration`, `SKU Velocity & Trends`, `Aging & Dead Stock`.
- **Filters:** Active Facility (global header), Client selector (Staff), `asOfDateUtc`, Observation Window (`30d`/`90d`/`180d`/`365d`), ABC Criteria & Class (`A`/`B`/`C`), Aging Bucket, Dead-Stock toggle, Heatmap Layer (`CubeUtilization`/`PalletUtilization`/`Aging`/`Velocity`).
- **KPI Cards:** Total On-Hand Units, Total Value (per currency), Dead Stock %, Expiring ≤30d Units, Fast-Moving SKU Count, Active Hotspots.
- **Charts & Visualizations:** Interactive SVG Spatial Grid Heatmap (migrated from `src/UI/InventoryHealthDashboard/components/WarehouseSpatialViewer.tsx` into pure CSS tokens, wired to `/api/v1/analytics/inventory-health/facility/{id}/unified-dashboard`, `/spatial-projection`, `/hotspots`, `/zone-rollups`), ABC Pareto cumulative SVG curve, Velocity distribution bars.
- **Tables & Drill-Downs:** Paginated Ranked ABC SKUs table, ABC Version Migration table (Promotions/Demotions), SKU Multi-Window comparison drawer (`30d/90d/180d/365d`), Lot-level Aging & Expiry modal (`/sku/{itemId}/lots`).
- **Authorized Actions:** `analytics:abc-policy:manage` → Trigger ABC Batch Calculation & edit policy; `analytics:inventory-aging:manage` → edit Aging Policy.

### 4.2 Phase 7.5.2 — Space Utilization & Slotting Optimization (`/app/analytics/slotting`)
- **Tabs:** `Space Utilization & Over-Capacity`, `Slotting Simulation & Relocations`, `Active Policies` (links to `/app/admin/policies/slotting` & `/app/admin/policies/affinity`).
- **Filters:** Active Facility, Zone filter, Client filter, Batch selector, Priority/Feasibility filter.
- **KPI Cards:** Usable vs. Occupied CBM %, Pallet Position Occupancy %, Over-Capacity Location Count, Pending Relocation Batches, Estimated Monthly Net Savings (`USD (normalized)`), High-Urgency Moves.
- **Charts & Visualizations:** Zone-level CBM & Weight Utilization horizontal bar chart; Priority Score breakdown bar (`Benefit 35% / Urgency 30% / Suitability 20% / Low Disruption 15%`).
- **Tables & Drill-Downs:** Over-Capacity Alerts table, Location Utilization table, Prioritized Relocation Recommendations table (migrated from `src/UI/SlottingOptimizationDashboard` to `tokens.css` light theme + `apiClient`), Recommendation Detail Modal showing 2D geometric fit, ergonomics, travel savings, handling/movement/disruption costs, and 3-month amortization math.
- **Authorized Actions (`analytics:slotting:manage`):** Run Simulation (`/simulate`), Prioritize Relocations (`/relocations/prioritize`), Submit for Review, Approve Plan, Cancel Batch (advisory plan approval — never mutates `StockOnHand`).

### 4.3 Phase 7.5.3 — Workforce Analytics (`/app/analytics/workforce`)
- **Tabs:** `Facility Productivity`, `Worker Breakdown & Logs`, `Labor Standards`, `Labor Cost Analysis` (guarded by `analytics:workforce:cost-view`).
- **Filters:** Active Facility, Date / Date Range (`startDateUtc`–`endDateUtc`), Activity Type, Zone.
- **KPI Cards:** Active Workers, Average Efficiency %, Utilization %, Units Per Hour (UPH), Productive vs. Idle Minutes, Direct Labor Cost / Unit (with explicit note when wage currency is unconfigured).
- **Charts & Visualizations:** Efficiency vs. Utilization distribution bars by activity type; Idle-time breakdown chart.
- **Tables & Drill-Downs:** Worker Productivity Summary table → click worker to inspect Task Execution Logs (`/worker/{id}/task-logs`) and Idle Intervals (`/worker/{id}/idle-intervals`); Labor Standards table.
- **Authorized Actions (`analytics:workforce:manage-standards`):** Create/update `LaborStandardProfile` modal.

### 4.4 Phase 7.5.4 — Transportation & Carrier Analytics (`/app/analytics/transportation`)
- **Tabs:** `Carrier Scorecards & Transit`, `Delivery Exceptions`, `Claims Readiness` (`analytics:transportation:claims:view`), `Freight Cost, Variance & Margin` (`analytics:transportation:financial:view`).
- **Reuse:** Migrate tested domain types, null-denominator `"Not available"` formatting, and 15-significant-digit numeric formatting from `src/UI/TransportationDashboard` into `Nexus3PLFrontend` using `apiClient` and `tokens.css`.
- **Filters:** Active Facility, Carrier Code selector, Date Range, Service Level, Client (Staff).
- **KPI Cards:** OTDR %, FADR %, Exception Rate %, P90 Transit Days, Statistical Reliability badge (`SampleSize >= 30`), Claims Ready vs. Blocked Count, Realized Freight Margin (`USD (normalized)`), Accessorial Leakage (`USD (normalized)`).
- **Charts & Visualizations:** Transit Time Percentile SVG Box Plot (`P50/P75/P90/P95`) + 5-bucket histogram; Exception Fault Attribution bar chart; Quoted vs. Estimated vs. Billed vs. Reconciled freight waterfall.
- **Tables & Drill-Downs:** Carrier Scorecard comparison, Facility Claims Readiness paged table → Shipment Evidence Checklist modal (explicitly noting missing valuation gate where applicable), Invoice Discrepancy Queue, Accessorial Leakage breakdown, Rate-Card Compliance table, Shipment Financial Reconciliation modal.

### 4.5 Phase 7.5.5 — Profitability & Cost-to-Serve (`/app/analytics/profitability`)
- **Filters:** Active Facility, Client (Staff), Date Range (`startDateUtc`–`endDateUtc`).
- **Currency Partitioning:** Strictly separate `CurrencyPartitionCard` sections per currency (`NPR`, `USD`, etc.) — **never** sum across currencies.
- **KPI Cards (per currency):** Projected Revenue (`Storage + Handling + Freight + VAS`), Direct Cost (`Freight + Direct Labor`), Projected Gross Contribution, Gross Margin %, Cost-to-Revenue %, Observation Days, Prior-Period Delta badges.
- **Labeling:** Explicitly labeled *"Projected Commercial Contribution (excludes unallocated overhead)"*; unavailable cost components rendered as `"Not available"`, never `0`.
- **Charts & Tables:** Revenue vs. Direct Cost stacked bar chart by client/facility; Client Contribution table → Shipment Financial Drill-Down modal (`/api/v1/analytics/profitability/shipments/{shipmentId}`).

### 4.6 Phase 7.5.6 — Intelligent Monitoring & Alerts (`/app/analytics/monitoring`)
- **Tabs:** `Active & Historical Alerts`, `Monitoring Rules`.
- **Filters:** Active Facility, Client (Staff), Alert Status (`Open`/`Acknowledged`/`Resolved`), Metric Type (`StockAvailable`, `DamagedStockPercent`, `ShipmentTransitHours`, `SlaLateHours`, `FreightVariancePercent`).
- **KPI Cards:** Open Critical/Warning Alerts, Acknowledged Alerts, Active Rules, Stale Evidence Count (highlighting rules with old/missing `LastObservedAtUtc` — explicitly noting absence of evidence is not recovery).
- **Tables & Workflows:**
  - Alerts paginated table with **Acknowledge** and **Resolve** (modal requiring non-empty resolution notes) actions (`analytics:monitoring:manage`), plus level-triggered reopen history.
  - Rules table with Create/Edit modal, Enable/Disable toggle, and **Evaluate Now** button (`POST /rules/{id}/evaluate`).
  - Explicit banner noting `MonitoringEvaluationWorker` schedule status and that `FreightVariancePercent` is indicative, not an invoice audit.

### 4.7 Phase 7.5.7 — Decision Intelligence Advisory (`/app/analytics/decisions`)
- **Tabs:** `Labor Clearance Advisory` (`analytics:decisions:labor:view`, **Staff-only** — hidden and API-denied for Clients), `Carrier Performance Advisory` (`analytics:decisions:transportation:view`).
- **Mandatory Advisory Banner:** Clearly states recommendations are **advisory only** (zero automatic operational mutations), labor projections are **historical throughput extrapolation (not ML)**, and carrier rankings reflect **historical delivery performance (not live rate quotes or contractual SLA guarantees)**.
- **Labor Tab:** Facility selector + historical window → Open Pick Units, Unassigned Tasks, Historical Pick Rate (units/hr), Linear Estimated Clearance Hours, and transparent advisory notes.
- **Carrier Tab:** Multi-select 1–20 Carrier Codes + Service Level + Date Range → Ranked Eligible Carriers table (`SampleSize >= 30`, ordered by OTDR DESC → Avg Transit ASC) + separate **Unranked / Insufficient Evidence** section showing excluded carriers and sample counts explicitly (never `0%` quality).

---

## 5. Refined Phase 7.5 Execution Sequence & Acceptance Criteria

| Stage | Scope & Deliverables | Backend Prerequisites | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **Phase 7.5.0** *(Current — Complete)* | Discovery, gap audit & pre-implementation specification | None (read-only) | Both docs committed; zero code/migration changes; independent acceptance gate cleared |
| **Phase 7.5.1** | Shared analytics UI kit (`src/components/analytics/`) + **Inventory Intelligence** (`/app/analytics/inventory`) + Control Tower `FacilityTimezone` fix | Upgrade Inventory Health/ABC/Velocity/Aging auth to DB-authoritative; fix `POST movement-events` permission; fix `AnalyticsQueryService.cs:701` timezone | All 4 tabs live against PostgreSQL 16; SVG spatial heatmap migrated; Tier-1 auth unit & PG checks; Vitest + Live Playwright passing |
| **Phase 7.5.2** | **Space Utilization & Slotting Optimization** (`/app/analytics/slotting`) | Upgrade non-policy Slotting endpoints & `RelocationRecommendationService` to DB-authoritative `ForbiddenException` | Space utilization, over-capacity alerts, simulation, relocation prioritization & review/approve/cancel lifecycle live; advisory-only invariant verified |
| **Phase 7.5.3** | **Workforce Analytics** (`/app/analytics/workforce`) | Upgrade Workforce endpoints & `POST standards` to DB-authoritative; reconcile `WorkforceSelfView` | Facility/worker KPIs, task logs, idle intervals, standards CRUD, and `cost-view`-gated cost analysis live & RBAC-verified |
| **Phase 7.5.4** | **Transportation & Carrier Analytics** (`/app/analytics/transportation`) | Retire/supersede standalone `TransportationDashboard` micro-app wiring; confirm `TransportationAnalyticsAuthorization` DB checks | All 11 endpoints integrated into `Nexus3PLFrontend`; null-denominator `"Not available"`, 15-sig-digit formatting, USD-normalized badges, and RBAC verified |
| **Phase 7.5.5** | **Profitability & Cost-to-Serve** (`/app/analytics/profitability`) | None beyond existing `ProfitabilityIntelligenceController` | Strict per-currency partitions (`NPR` & `USD` separate), prior-period deltas, shipment drill-down, non-zero null handling |
| **Phase 7.5.6** | **Intelligent Monitoring & Alerts** (`/app/analytics/monitoring`) | None beyond existing `MonitoringController` | Rule CRUD, toggle, manual evaluate, alert acknowledge/resolve with mandatory notes, stale-evidence display |
| **Phase 7.5.7** | **Decision Intelligence Advisory** (`/app/analytics/decisions`) + Control Tower optional `hourly-pacing` / `sla` / `multi-facility` panels | None beyond existing `DecisionIntelligenceController` | Staff-only Labor extrapolation, Carrier ranking + unranked/insufficient-evidence section, truthful non-ML advisory banners |
| **Phase 7.5.8** | **Consolidated Analytics Acceptance** | Optional `TD-06` polish if selected | Full `.NET` suite, PostgreSQL `PG-1`–`PG-135+` (including analytics RBAC & multi-country checks), Vitest, 4-viewport Live Playwright (`NP` + `US`), 3/3 CI green, final Phase 7.5 acceptance report |

---

## 6. Consolidated Verification Strategy (for Phases 7.5.1–7.5.8)

1. **Backend Regression (`.NET`):** Preserve all 1,627 baseline tests + add DB-authoritative authorization tests (SuperAdmin, facility Staff, Client with/without `ClientFacilityAccess`, Driver `403`, cross-tenant/cross-facility tampering) for every hardened analytics endpoint.
2. **PostgreSQL 16 Verification (`Phase73PostgresCheck`):** Preserve `PG-1`–`PG-134` + add `PG-135+` verifying live PostgreSQL analytics authorization, multi-currency partitioning (`NPR` vs `USD`), and facility timezone resolution.
3. **Frontend Unit & Component Tests (`Vitest`):** Preserve all 141 baseline tests + add dedicated Vitest suites for each new analytics dashboard covering KPI rendering, null-denominator handling, multi-currency separation, RBAC guards, loading/empty/error/retry states, and advisory notices.
4. **Live Backend Playwright E2E:** Preserve all 13 baseline live scenarios + add multi-country (`NP`/`NPR` + `US`/`USD`) analytics navigation, permission boundary, and 4-viewport (`1440`/`1024`/`768`/`375`) responsive overflow tests.
5. **Preservation Guarantees:** Zero unnecessary migrations; D2/D5 production external integration gates remain disabled; `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`.
