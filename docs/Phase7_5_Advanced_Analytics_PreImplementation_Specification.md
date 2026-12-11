# Phase 7.5 — Advanced Analytics & Decision Intelligence Pre-Implementation Specification

**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Implementation Baseline SHA:** `ea413f9c5b5fa7d76f2721c642d98642d366b127`  
**Companion Discovery Audit:** [Phase7_5_0_Advanced_Analytics_Discovery_And_Gap_Audit.md](Phase7_5_0_Advanced_Analytics_Discovery_And_Gap_Audit.md)  
**Stage Type:** Consolidated Pre-Implementation Specification only (no production code, no migrations; Phase 7.5.1A authorized separately)  
**Formal Acceptance:** **ACCEPTED** (`6cc03df5dcf94263e274a56798de6980010f3f39`; P750-F01 through P750-F06 accepted as authoritative planning specification; underlying implementation defects remain open until their respective implementation stages)

---

## 1. Architectural Principles & Non-Negotiable Standards

1. **Single Enterprise Frontend Shell (`src/UI/Nexus3PLFrontend`):**
   All analytics dashboards live inside `Nexus3PLFrontend` using `AppShell`, `Sidebar`, `Header`, `FacilityContext`, `AuthContext`, `PermissionGuard`, `apiClient`, and `tokens.css`/`dashboard.css`. Do not add Tailwind CSS or maintain parallel standalone micro-apps.
2. **Zero Unnecessary Charting Dependencies:**
   Build a compact, accessible pure-SVG/CSS visualization kit (`src/components/analytics/`: `AnalyticsFilterBar`, `CurrencyPartitionCard`, `HorizontalBarChart`, `ParetoCurveSvg`, `PercentileRangeChartSvg`, `SpatialGridHeatmapSvg`, `FreshnessBadge`, `AdvisoryNoticeBanner`) using `tokens.css` variables.
3. **Truthful Analytical Labeling & Unavailable-State Discipline (`P750-F05`):**
   - Zero trained ML/AI models exist; never represent deterministic math, threshold rules, frequentist tests, or heuristics as AI/ML.
   - Display explicit `Unavailable`, `Incomplete`, `Stale`, or `Insufficient Evidence` states instead of fabricated zeros or misleading success banners.
   - Never label partial percentile summaries (`P50/P75/P90/P95`) as conventional box plots (which require `Q1/P25`, min/max whiskers, and outlier fences).
4. **Authoritative Multi-Country Monetary, Calendar & Timezone Semantics (`P750-F02`):**
   - Never treat USD-normalized labels as sufficient remediation when underlying calculations assume invalid monetary units or Western-only weekends.
   - Never sum across currencies (`NPR` + `USD`). Where an additive database migration is genuinely required for authoritative currency provenance (e.g., `DailyWorkerProductivitySummary.Currency`, `SlottingPolicy.CurrencyCode`, `CarrierFreightCostSummary` multi-currency reporting), introduce a targeted additive migration in the relevant implementation stage (zero migrations in Phase 7.5.0).
5. **Advisory-Only Recommendations & Authoritative Backend Data:**
   - Zero fabricated/hardcoded production metrics.
   - Recommendations remain strictly advisory unless an existing authorized workflow explicitly supports execution (e.g., `slotting:manage` plan approval, `monitoring:manage` alert resolution).

---

## 2. Phase 7.5.1A — Consolidated Analytics Security Foundation (`P750-F01`, Mandatory Prerequisite)

No Phase 7.5 dashboard UI may ship before Phase 7.5.1A closes all backend analytics authorization gaps across all **13 analytics controllers (91 actions)**:

1. **Unified DB-Authoritative `AnalyticsAuthorization` Service:**
   - Reuses `PartnerMasterAuthorization.VerifyAuthenticatedCallerAsync` to verify live DB user active/non-deleted status, live DB roles, and live DB permissions (closing JWT claim staleness on both Tier-3 and Tier-2 controllers).
   - Explicitly rejects `UserType.Driver` (`403 Forbidden`) across all analytics endpoints.
   - Enforces Staff (`AssignedFacilityId` + `MultiFacilityView` where applicable), Client (`ClientId` + active non-revoked `ClientFacilityAccesses`), and SuperAdmin scope rules consistently.
   - Enforces `X-Facility-Id` and `X-Tenant-Id` header consistency with route/query/body payloads (`403` on mismatch).
   - Enforces strict null-client scope validation: facility-wide (`clientId == null`) queries/writes are permitted only for authorized Staff/SuperAdmin (never Clients).
   - Enforces consistent HTTP `401` (unauthenticated), `403` (forbidden/cross-scope), and `404` (non-existent within authorized scope) semantics.
2. **All 8 Tier-3 Controllers Upgraded (55 actions):**
   `ControlTowerController`, `WorkforceAnalyticsController`, `InventoryAgingAnalyticsController`, `SpaceUtilizationAnalyticsController`, `SkuVelocityAnalyticsController`, `AbcClassificationAnalyticsController`, `InventoryHealthAnalyticsController`, and the 12 non-policy actions of `SlottingOptimizationController`.
3. **All 5 Unscoped `AnalyticsProjectionService` Write Endpoints Hardened:**
   - `POST /api/v1/analytics/workforce/standards` (`analytics:workforce:manage-standards` + facility/zone scope check)
   - `POST /api/v1/analytics/inventory-aging/policy` (`analytics:inventory-aging:manage` + facility/client scope check)
   - `POST /api/v1/analytics/abc-classification/policy` (`analytics:abc-policy:manage` + facility/client scope check)
   - `POST /api/v1/analytics/abc-classification/facility/{facilityId}/calculate-batch` (`analytics:abc-policy:manage` + facility/client scope check)
   - `POST /api/v1/analytics/sku-velocity/movement-events` — **Dedicated Write Permission:** introduce `Permissions.Analytics.SkuVelocityIngest` (`analytics:sku-velocity:ingest`) rather than reusing read-only `inventory:view` or unrelated ABC/aging permissions. Preserve internal/background operational ingestion paths separately from user-facing HTTP ingestion mutations.
4. **Tier-2 Hardening (23 actions across 4 controllers):**
   Upgrade `TransportationAnalyticsAuthorization` (`TransportationAnalyticsController`, `ProfitabilityIntelligenceController`, `DecisionIntelligenceController`, `MonitoringController`) to verify live DB user status, role membership, and permission revocation rather than relying solely on JWT claims.
5. **Relocation Recommendation Authorization & `WorkforceSelfView`:**
   - Replace `UnauthorizedAccessException` with `ForbiddenException` in `RelocationRecommendationService` and enforce tenant scope even when `clientId == null`.
   - Reconcile `Permissions.Analytics.WorkforceSelfView` (`analytics:workforce:self-view`) on `WorkforceAnalyticsController` so operators can query only their own `workerUserId` without granting facility-wide `analytics:workforce:view`.

---

## 3. Multi-Country Analytics Correctness Specification (`P750-F02`)

| Analytics Domain | Source Currency | Effective Reporting Currency | FX Provenance & Missing-Rate Behavior | Facility-Local Date Boundaries | Calendar / Holiday & Cost Policy Reuse | Cross-Currency Restriction & Required Remediation |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Control Tower** | N/A (physical counts) | N/A | N/A | Replace hardcoded `"America/Chicago"` (`AnalyticsQueryService.cs:701`) with `Facility.Timezone`; support local-day window conversion | Reuse `Facility.Timezone` & `FacilityCalendar` | Fix timezone hardcode in Phase 7.5.1A/7.5.7; display local + UTC timestamps |
| **Inventory Aging, Velocity & ABC** | `Item.UnitPriceCurrencyCode` / `Client.Currency` | Partitioned by `Currency` (facility default when single-currency) | No silent FX guessing; if multi-currency facility rollup requested without FX rate, partition by currency or return explicit `FX_RATE_UNAVAILABLE` | Bucket snapshots using facility-local business date | Reuse `InventoryAgingPolicy`, `AbcClassificationPolicy`, `Client.Currency` | **Mandatory (7.5.1B):** Remove hardcoded `10m` unit-cost fallback (mark unpriced SKUs as `CostUnavailable`); partition multi-currency values; remove `"USD"` default when client/facility currency exists |
| **Space, Slotting & Product Affinity** | Facility / Client operating currency (`Facility.DefaultCurrencyCode` / `Client.Currency`) | Policy `CurrencyCode` (additive migration if needed on `SlottingPolicy` & `SlottingRecommendation`) | Same-currency calculation using configurable `SlottingPolicy` labor/handling/disruption rates; missing currency fails closed | Simulation `asOfDateUtc` mapped to facility timezone | Reuse `SlottingPolicy`, `ProductAffinityPolicy`, `Facility.DefaultCurrencyCode` | **Mandatory (7.5.2):** Parameterize slotting labor & cost rates by policy currency (additive migration for `CurrencyCode` provenance) instead of hardcoded `$25/hr` USD assumptions |
| **Workforce Analytics** | Facility / HR wage currency (`Facility.DefaultCurrencyCode`) | `DailyWorkerProductivitySummary.Currency` (additive migration) | Single-facility currency; never sum multi-facility labor costs across currencies without explicit FX | Shift & daily summaries aligned to `Facility.Timezone` | Configurable shift/break minutes on `LaborStandardProfile` / `FacilityCalendar` (replacing fixed 480m/30m) | **Mandatory (7.5.3):** Add currency provenance to `DailyWorkerProductivitySummary` & `LaborStandardProfile`; display `"Not configured"` if wage rate is absent |
| **Transportation, SLA & Freight** | `CarrierCostRecord.Currency`, `InvoiceLine.Currency`, `CarrierRateAgreement.Currency` | Partitioned by source currency OR explicitly requested `reportingCurrency` via `IFxRateProvider` (`FxRateRecord` / NRB / FRB / ECB) | Record FX rate date, source bulletin, and SHA-256 provenance; missing FX rate marks shipment `FxUnavailable` (never silently `0` or forced USD crash) | SLA cutoff evaluated in `CarrierContractualSlaPolicy.CutoffTimeZone` / `Facility.Timezone` | **Mandatory (7.5.4):** Wire `IWorkingCalendarService` + `HolidayCalendar` into `CarrierContractualSlaPolicy.CalculateCommittedDeliveryDate` (supporting Nepal Saturday-only weekend & country holidays) | **Mandatory (7.5.4):** Remove forced `"USD"`-only normalization in `FreightReconciliationService` & `FreightCostVarianceService`; allow facility/client reporting currency or per-currency partitions |
| **Profitability & Cost-to-Serve** | `DailyClientProfitabilitySummary.Currency` | Strictly partitioned per currency (`NPR`, `USD`, etc.) | Never mixes currencies; prior-period delta computed strictly within same currency | Align daily summary bucketing to `Facility.Timezone` | Reuse MDM-3.x billing & currency masters | Preserve strict per-currency partitioning; replace `"USD"` default on creation with authoritative `Client.Currency` / `Facility.DefaultCurrencyCode` |
| **Monitoring & Alerts** | Metric-specific (`FreightVariancePercent` is dimensionless ratio within same currency) | Dimensionless % or facility/client currency | Compute `FreightVariancePercent` within matching source currency (not USD-only projection) | Evaluate timestamps in UTC; display in `Facility.Timezone` | Reuse `MonitoringRule` + `Facility.Timezone` | **Mandatory (7.5.6):** Ensure `FreightVariancePercent` evaluates native-currency variance safely for NPR & USD tenants |
| **Decision Intelligence** | N/A (physical units/hr & delivery days) | N/A | N/A | Window dates resolved against `Facility.Timezone` | Reuse `CarrierScorecardService` (with fixed SLA calendar) | Never mix currencies; preserve strict Staff-only Labor boundary |

---

## 4. Analytical Calculation & Freshness Lifecycle Matrix (`P750-F04`)

| Capability | Execution Mode | Prerequisite Inputs | Idempotency & Concurrency Safeguards | Authorized Manual Refresh | Configurable Schedule (Local vs Phase 8) | Freshness Timestamp | Stale / Missing Snapshot Behavior | Failure & Retry Semantics | Local Dev Without External Creds |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Control Tower Projections** | Event-driven (operational ingestion) + query-time | Inbound, Putaway, Pick, Pack, Dispatch, Yard events | `AnalyticsIngestionJournal` + `pg_advisory_xact_lock(63880001)` + `AnalyticsEventDeduplicationRecord` | UI manual sync + SuperAdmin journal replay (`RestoreJournalAsync`) | Real-time on events; optional local/Phase 8 reconciliation job | `asOfUtc` / `LastUpdatedAtUtc` | Stale badge (`> 15 min`); empty-state banner if no snapshots | Durable journal allows deterministic replay; UI retry button | 100% local (PostgreSQL + Redis) |
| **ABC Classification** | On-demand batch + optional scheduled | `InventoryMovementEventLog`, `Item`, `AbcClassificationPolicy` | `AbcClassificationScopeVersion` monotonic versioning + PG lock | `POST /abc-classification/facility/{id}/calculate-batch` (`analytics:abc-policy:manage`) | Configurable policy window; optional Hangfire recurring job (off by default locally; activated in Phase 8) | `CalculatedAtUtc` + `Version` | Empty state with "Run Classification Batch" CTA; stale warning if older than policy cadence | Transactional rollback on failure; safe idempotent re-run | 100% local |
| **SKU Velocity & Aging** | Event-driven movement log + scheduled/on-demand snapshot | `StockOnHand`, `InventoryLot`, `InventoryMovementEventLog`, `InventoryAgingPolicy` | Journal deduplication + daily `(Facility, Client, Item, Date)` upsert | Authorized snapshot refresh endpoint (Phase 7.5.1B) | Daily local/Phase 8 Hangfire job (opt-in via `Hangfire:Enabled`) | `SnapshotDateUtc` / `CalculatedAtUtc` | Explicit `"No snapshot for date"` state + stale badge (`> 24h`) | Transactional retry via Npgsql execution strategy | 100% local |
| **Space Utilization & Spatial Heatmap** | Scheduled/on-demand snapshot + query-time 3D projection | `Location` geometry, `StockOnHand`, `DailyLocationSpaceUtilizationRecord` | Daily `(Facility, Location, Date)` idempotent upsert | Authorized snapshot refresh (Phase 7.5.2) | Daily optional Hangfire job (Phase 8 production activation) | `SnapshotDateUtc` | Unmapped coordinates flagged explicitly; empty state if no snapshot | Safe re-run; UI retry | 100% local |
| **Slotting & Relocation Plans** | On-demand simulation | `StockOnHand`, `Location`, `Item`, `SkuVelocity`, `ProductAffinityPair`, `SlottingPolicy` | Persisted `SlottingRecommendationBatch` (Draft → InReview → Approved/Cancelled) | `POST /slotting/simulate` & `/relocations/prioritize` (`analytics:slotting:manage`) | On-demand only (advisory) | `CreatedAtUtc` / `SimulatedAtUtc` | Stale-data warning if stock/velocity changed since simulation | Atomic batch creation; zero `StockOnHand` mutation | 100% local |
| **Product Affinity Mining** | On-demand mining + optional scheduled | Non-draft/non-cancelled `OutboundOrder` + `OutboundOrderLine`, `ProductAffinityPolicy` | Transactional replace of `(FacilityId, ClientId)` pairs/clusters under scope lock | `POST /api/v1/analytics/affinity/facility/{id}/mine` (`analytics:slotting:manage`) | Optional weekly Hangfire job (Phase 8) | `MinedAtUtc` + `QualifyingOrderCount` | Explicit `"Insufficient Evidence"` if `orders < minOrderCount` | Transactional rollback preserves prior pairs on failure | 100% local |
| **Workforce Productivity** | Event-driven task/idle ingestion | `WorkerTaskExecutionLog`, `WorkerIdleIntervalRecord`, `LaborStandardProfile` | High-water mark overlap clipping + journal deduplication | UI refresh + standards update | Event-driven; optional daily summary reconciliation | `DateUtc` / `LastTaskCompletedAtUtc` | Empty state when no logs; `"Standards Not Configured"` fallback badge | Journal replay + UI retry | 100% local |
| **Transportation, Claims & Freight** | Event-driven projections + query-time reconciliation | Shipments, Tracking, Exceptions, `CarrierCostRecord`, `InvoiceLine`, `FxRateRecord` | Journal deduplication + as-of immutable timestamp queries | UI refresh + manual FX rate selection | Event-driven; optional daily reconciliation sweep | `AsOfUtc` / `LastReconciledAtUtc` | `SampleSize < 30` flagged `"Insufficient Sample"`; missing FX flagged `"FX Unavailable"` | Query-time safe; zero mutation of invoices/costs | 100% local (embedded FRB/ECB/BOE + local `FxRateRecord`, zero external API creds) |
| **Profitability & Cost-to-Serve** | Event-driven billing/labor ingestion + query-time | `DailyClientProfitabilitySummary`, `ReconciledShipmentFinancialsDto` | Journal deduplication + per-currency partition aggregation | UI date-range refresh | Event-driven | `AsOfUtc` + `ObservationDays` | Missing cost components shown as `"Not available"`, never `0` | Query-time safe | 100% local |
| **Monitoring & Alerts** | Scheduled background worker + on-demand | Persisted `MonitoringRule` + live operational/analytics tables | PostgreSQL `pg_advisory_xact_lock` per `RuleId` | `POST /monitoring/rules/{id}/evaluate` (`analytics:monitoring:manage`) | `MonitoringEvaluationWorker` (`PeriodicTimer` 5m; `Monitoring:Enabled=false` default locally; enabled in Phase 8) | `LastEvaluatedAtUtc` / `LastObservedAtUtc` | Stale/missing evidence explicitly flagged (absence of evidence is **not** recovery) | Per-rule isolation; failed rule logs error without blocking other rules | 100% local |
| **Decision Intelligence** | Query-time | Open `PickTasks`, `WorkerTaskExecutionLogs`, `ICarrierScorecardService` | Read-only | UI refresh | Query-time only | `EvaluatedAtUtc` | Unranked/insufficient-evidence carriers listed separately; zero-rate labor shows `"Not available"` | Read-only safe | 100% local |

---

## 5. Truthful Analytical Outputs — Disposition of Stubbed & Incomplete Calculations (`P750-F05`)

| # | Metric / Assumption | Current Defect | Mandatory Disposition | Target Phase |
| :---: | :--- | :--- | :--- | :---: |
| 1 | **`PackingDelays` & `DispatchDelays` (`GetFacilityBottlenecksAsync`)** | Hardcoded `BottleneckSeverity.Normal`, `QueueDepth = 0`, `MetricValue = 0m` | **Must Complete:** Compute from real open `PackingSessions`/`Packages` and `ReadyForDispatch` un-dispatched `Shipments` (or explicitly return `Status = Unavailable` with `MetricValue = null` until populated — never fabricate `Normal / 0`). | **7.5.7** |
| 2 | **Claims Valuation Readiness (`ClaimsReadinessService`)** | `bool hasValuation = false` hardcoded | **Explicitly Unavailable (until Shipment Declared Value exists):** Surface valuation checklist item as `"Unavailable — Declared goods valuation not captured"` with clear explanation rather than silently blocking `ReadyForReview` with no reason. | **7.5.4** |
| 3 | **Seasonal SKU Classification (`CalculateSkuVelocityAsyncCore`)** | Hardcoded `isSeasonal = false` in batch | **Must Complete:** Align batch calculation with `GetSkuVelocityMultiWindowComparisonAsync`'s deterministic 30/90/180d seasonal heuristic (and label as *Rule-Based Multi-Window Heuristic*, not ML). | **7.5.1B** |
| 4 | **Workforce Shift & Break Assumptions** | Fixed `480m` shift / `30m` break | **Must Make Configurable:** Read shift/break duration from `LaborStandardProfile` / `FacilityCalendar` with explicit display of effective shift minutes used. | **7.5.3** |
| 5 | **Inventory Unit-Cost Fallback (`10m`)** | Substitutes `10m` when `Item.UnitPrice` & movement `UnitCost` are `0` | **Must Remove Fabricated Fallback:** Never invent a `10m` cost; flag unpriced SKUs as `CostUnavailable` and exclude from monetary totals while keeping unit counts accurate. | **7.5.1B** |
| 6 | **Fixed USD Slotting Labor & Disruption Costs** | Hardcoded `$25/hr`, `$0.10/unit`, `$15` USD | **Must Parameterize:** Read currency-scoped rates from `SlottingPolicy` (with additive `CurrencyCode` column) and display currency & rate assumptions transparently in the Recommendation Detail Modal. | **7.5.2** |
| 7 | **Insufficient Statistical Samples** | Carrier `SampleSize < 30`, Affinity `orders < minOrderCount` | **Explicit Insufficient-Evidence State:** Separate unranked/insufficient-sample items into a dedicated UI section with sample count (`n = X / 30 required`); never render `0%` quality or `0` lift. | **7.5.2 / 7.5.4 / 7.5.7** |
| 8 | **Missing Financial / Operational Evidence** | Null denominators, missing FX, missing `LastObservedAtUtc` | **Explicit Unavailable / Stale State:** Render `"Not available"` or `"Stale Evidence"` badges; never coerce nulls to `0`. | **All Stages** |

---

## 6. Product Affinity Integration Specification (`P750-F03` — Mandatory in Phase 7.5.2)

- **Backend Endpoints (reusing `ProductAffinityMiningService`, zero trained ML models):**
  - `GET /api/v1/analytics/affinity/facility/{facilityId}/pairs` (`[HasPermission("analytics:slotting:view")]` + DB-authoritative `AnalyticsAuthorization`, query: `clientId`, `minLift`, `onlySignificant`, `page`, `pageSize`).
  - `GET /api/v1/analytics/affinity/facility/{facilityId}/clusters` (`[HasPermission("analytics:slotting:view")]` + DB-authoritative scope isolation).
  - `POST /api/v1/analytics/affinity/facility/{facilityId}/mine` (`[HasPermission("analytics:slotting:manage")]` + DB-authoritative scope isolation, triggers `ProductAffinityMiningService.MineAffinityAsync`).
- **UI Specification (Tab inside `/app/analytics/slotting` — *Space, Slotting & Product Affinity*):**
  - **Methodology Disclosure Banner:** Explicitly states *"Frequentist Market-Basket Association Analysis with Yates-corrected Chi-Square and Benjamini-Yekutieli FDR control (α = 0.05) — deterministic statistics, not trained ML."*
  - **Pairs Table:** Item A / Item B SKUs, Co-Occurrence Count, Support %, Confidence (`A→B`, `B→A`), Lift, Kulczynski, Chi-Square, p-value, BY-FDR Significant badge, Qualifying Order Sample Size (`n`).
  - **Clusters View:** Anchor SKU + co-located cluster members with explainable co-location rationale (within-cluster lift sum & pick frequency) linking directly to Slotting simulation.
  - **Freshness & Insufficient-Evidence States:** Displays `MinedAtUtc`, qualifying order count, and clear `"Insufficient Order History"` state when `totalQualifyingOrders < minOrderCount`.

---

## 7. Navigation, Visualization & Revised 9-Stage Implementation Roadmap

### Sidebar Grouping (`INTELLIGENCE & OVERSIGHT` in `Sidebar.tsx`)
| Order | Label | Route | Required Permission(s) | Allowed UserTypes |
| :---: | :--- | :--- | :--- | :--- |
| 1 | Control Tower *(existing + completed)* | `/app/dashboard` | `analytics:control-tower:view` | `Staff`, `Client` |
| 2 | Inventory Intelligence | `/app/analytics/inventory` | `analytics:inventory-health:view` | `Staff`, `Client` |
| 3 | Space, Slotting & Affinity | `/app/analytics/slotting` | `analytics:warehouse-heatmap:view` OR `analytics:slotting:view` | `Staff` |
| 4 | Workforce Analytics | `/app/analytics/workforce` | `analytics:workforce:view` OR `analytics:workforce:self-view` | `Staff` |
| 5 | Transportation & Carrier Analytics | `/app/analytics/transportation` | `analytics:transportation:view` OR `analytics:transportation:claims:view` OR `analytics:transportation:financial:view` | `Staff`, `Client` |
| 6 | Profitability & Cost-to-Serve | `/app/analytics/profitability` | `analytics:profitability:view` | `Staff`, `Client` |
| 7 | Monitoring & Alerts | `/app/analytics/monitoring` | `analytics:monitoring:view` | `Staff`, `Client` |
| 8 | Decision Intelligence | `/app/analytics/decisions` | `analytics:decisions:labor:view` OR `analytics:decisions:transportation:view` | `Staff`, `Client` *(Labor tab Staff-only)* |

*(Note: Transportation transit visualization uses a **Percentile Range Chart (`P50/P75/P90/P95`)** + 5-bucket histogram — not a conventional box plot.)*

### Revised Implementation Sequence & Acceptance Criteria

| Stage | Scope & Domain Remediation | Calculation Lifecycle & Schema Notes | Acceptance Gate Criteria |
| :--- | :--- | :--- | :--- |
| **Phase 7.5.0** *(Current)* | Consolidated discovery, gap audit & pre-implementation specification | Zero code/migrations | All `P750-F01`–`P750-F06` resolved in docs; independent gate cleared |
| **Phase 7.5.1A** | **Consolidated Analytics Security Foundation** (all 13 controllers / 91 actions: Tier-3 upgrade, 5 unscoped writes, Tier-2 live DB checks, dedicated `analytics:sku-velocity:ingest`, Driver `403`, `RelocationRecommendationService` `ForbiddenException`, `WorkforceSelfView`) | Preserves internal operational ingestion vs HTTP writes; zero migrations | Dedicated `.NET` + PostgreSQL `PG-135` security regression suite covering SuperAdmin, Staff, Client (active/revoked), Driver `403`, null-client scope & header tampering; 3/3 CI green |
| **Phase 7.5.1B** | **Shared Analytics UI Kit & Inventory Intelligence** (`/app/analytics/inventory`: Spatial Heatmap, ABC Pareto & Migration, SKU Velocity, Aging & Dead Stock) | Remove `10m` cost fallback; align batch `isSeasonal`; fix `Facility.Timezone`; authorized snapshot/batch refresh | All 4 tabs live against PostgreSQL 16; SVG spatial heatmap migrated; Vitest + Live Playwright (`NP` & `US`) passing |
| **Phase 7.5.2** | **Space Utilization, Slotting Optimization & Product Affinity** (`/app/analytics/slotting`) | Additive `CurrencyCode` provenance migration on `SlottingPolicy`/`SlottingRecommendation` if required; new Affinity pairs/clusters/mine endpoints; advisory-only invariant | Space utilization, over-capacity, 2D slotting simulation, relocation review/approve/cancel, and BY-FDR Product Affinity pairs/clusters live & tested |
| **Phase 7.5.3** | **Workforce Analytics** (`/app/analytics/workforce`) | Additive `Currency` provenance on `DailyWorkerProductivitySummary` + configurable shift/break minutes | Facility/worker productivity, `WorkforceSelfView` self-scoping, task logs, idle intervals, standards CRUD, `cost-view`-gated cost analysis live & tested |
| **Phase 7.5.4** | **Transportation & Carrier Analytics** (`/app/analytics/transportation`, consolidating standalone `TransportationDashboard`) | Wire `IWorkingCalendarService` + `HolidayCalendar` into `CarrierContractualSlaPolicy`; remove forced USD-only freight normalization; explicit unavailable valuation state in Claims; **Percentile Range Chart (`P50/P75/P90/P95`)** | All 11 endpoints live inside `Nexus3PLFrontend`; Nepal Saturday-only weekend SLA verified; `"Not available"` & 15-sig-digit formatting verified |
| **Phase 7.5.5** | **Profitability & Cost-to-Serve** (`/app/analytics/profitability`) | Facility-local date alignment; authoritative default currency; strict per-currency partitions | Separate `NPR` & `USD` cards, prior-period deltas, shipment drill-down, non-zero null handling verified |
| **Phase 7.5.6** | **Monitoring & Alerts** (`/app/analytics/monitoring`) | Native-currency `FreightVariancePercent`; local/Phase 8 `MonitoringEvaluationWorker` schedule clarity | Rule CRUD, toggle, manual evaluate, alert acknowledge/resolve with mandatory notes, stale-evidence display verified |
| **Phase 7.5.7** | **Decision Intelligence & Control Tower Completion** (`/app/analytics/decisions` + `/app/dashboard` Hourly Pacing, SLA, Multi-Facility & real/honest Packing/Dispatch bottlenecks) | Truthful non-ML banners; real Packing/Dispatch bottleneck metrics (or explicit `Unavailable`) | Staff-only Labor extrapolation, Carrier ranking + unranked evidence, completed Control Tower panels verified |
| **Phase 7.5.8** | **Consolidated Multi-Country Analytics Acceptance** | Optional Hangfire local scheduling verification (production activation deferred to Phase 8); optional `TD-06` | Full `.NET` (1,627+), PostgreSQL (`PG-1`–`PG-135+`), Vitest (141+), 4-viewport multi-country (`NP` + `US`) Live Playwright, 3/3 CI green, final Phase 7.5 acceptance report |

---

## 8. Preservation Guarantees

- Zero production code changes or migrations during Phase 7.5.0.
- `main` and `origin/main` remain untouched at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- All D2/D5 production external integration gates remain disabled.
- User-owned local/untracked files (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `Warehouse3PL.slnLaunch.user`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) remain preserved untouched.
