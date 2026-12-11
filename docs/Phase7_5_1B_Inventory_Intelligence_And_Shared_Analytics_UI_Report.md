# Phase 7.5.1B — Shared Analytics UI Kit & Inventory Intelligence Report

**Status:** Complete — Stopped at Phase 7.5.1B Independent Acceptance Gate  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Accepted Baseline:** Implementation `539659374f22e2d84043265b32fc01011e6e9694` / Docs `173648520c988f7f2253f896061c59d96e3cfc4f` (CI #458, Phase 7.5.1A Formally Closed)  
**CI-Verified Implementation SHA:** `b4df2097fd19ee2c15c484d75479f57d10f75d22`  
**GitHub Actions CI:** Workflow **#464**, Run `48801552440`, Attempt `1` — **3/3 jobs PASSED**  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged)  
**New EF Core Migrations:** `0`  
**External Production Integration Gates (D2/D5):** Disabled / unchanged  

---

## 1. Shared Analytics UI Kit (`src/UI/Nexus3PLFrontend/src/components/analytics/`)

All components are built directly inside `Nexus3PLFrontend` using existing CSS design tokens (`src/styles/tokens.css`, `src/styles/analytics.css`), `AppIcon`, `AuthContext`, `FacilityContext`, `PermissionGuard`, `RouterContext`, and `apiClient` — with **zero** Tailwind, **zero** external charting dependencies, and **zero** separate frontend applications:

| Component | File | Capabilities |
| :--- | :--- | :--- |
| `AnalyticsFilterBar` | `src/components/analytics/AnalyticsFilterBar.tsx` | Active facility + country/timezone context pill, Staff/SuperAdmin client selector (or read-only tenant badge for Client), UTC as-of date picker, 30/90/180/365d observation window selector, refresh action |
| `AnalyticsKpiCard` | `src/components/analytics/AnalyticsKpiCard.tsx` | KPI value, unit, definition tooltip, semantic tone, explicit `Unavailable` state (never renders missing/null values as `0`) |
| `CurrencyPartitionCard` | `src/components/analytics/CurrencyPartitionCard.tsx` | Multi-currency partitioned valuation cards (`NPR`, `USD`, etc.) without cross-currency summing; explicit `MixedCurrencyPartitioned` and `CostUnavailable` warnings |
| `HorizontalBarChart` | `src/components/analytics/HorizontalBarChart.tsx` | Accessible CSS/SVG horizontal bar chart with toggleable HTML data table equivalent |
| `ParetoCurveSvg` | `src/components/analytics/ParetoCurveSvg.tsx` | Pure SVG ABC Pareto bar + cumulative percentage curve with Class A/B threshold guide lines and toggleable table equivalent |
| `SpatialGridHeatmapSvg` | `src/components/analytics/SpatialGridHeatmapSvg.tsx` | Pure SVG 2D warehouse floorplan adapted from `WarehouseSpatialViewer` (zoom/reset, shelf-level selector, 5 overlay layers, over-capacity/blocked indicators, explicit unmapped-location & missing-geometry notices, accessible location table toggle, click-to-drill-down) |
| `FreshnessBadge` | `src/components/analytics/FreshnessBadge.tsx` | Fresh / Stale (`>24h`) / Missing Snapshot badge showing both facility-local formatted timestamp, authoritative facility timezone, and local business date |
| `AnalyticsMethodologyNotice`, `AdvisoryNoticeBanner`, `AnalyticsLoadingState`, `AnalyticsEmptyState`, `AnalyticsErrorState` | `src/components/analytics/AnalyticsStatesAndNotices.tsx` | Consistent methodology/provenance notes, read-only advisory banner, loading, empty (with optional authorized recalculation CTA), and error+retry states |

---

## 2. Navigation, Route & Permissions

- **Navigation Group:** `INTELLIGENCE & OVERSIGHT` in `src/UI/Nexus3PLFrontend/src/components/layout/Sidebar.tsx`
- **Route:** `/app/analytics/inventory` wired in `src/UI/Nexus3PLFrontend/src/App.tsx`
- **Permissions & Role Enforcement:**
  - Read access: `analytics:inventory-health:view` (`Permissions.Analytics.InventoryHealthView`) — granted to authorized `Staff`, `SuperAdmin`, and seeded `ClientAdmin` (`DbInitializer.cs` updated idempotently to include read-only `InventoryHealthView`).
  - Explicit `Driver` exclusion in both frontend (`Sidebar` `allowedUserTypes: [UserType.Staff, UserType.Client]` + `InventoryIntelligencePage` explicit 403 block firing 0 analytics calls) and backend (`AnalyticsAuthorization`).
  - Staff-only panels (`/hotspots`, `/zone-rollups`, `/zones`) are omitted for `Client` callers so zero 403 noise is generated.
  - Authorized mutation controls:
    - `Run ABC Batch Calculation` & `Configure ABC Policy` require `analytics:abc-policy:manage` (non-Client).
    - `Recalculate Aging Snapshot` & `Configure Aging Policy` require `analytics:inventory-aging:manage` (non-Client).

---

## 3. Complete API Integration Matrix (`src/services/inventoryIntelligenceApi.ts`)

| Tab | Method & Endpoint | Permission | Scope | Notes |
| :--- | :--- | :--- | :--- | :--- |
| **A. Health & Heatmap** | `GET /api/v1/analytics/inventory-health/facility/{facilityId}/unified-dashboard` | `analytics:inventory-health:view` | Staff/Client/SA | Fixed legacy `/dashboard` mismatch |
| **A. Health & Heatmap** | `GET /api/v1/analytics/inventory-health/facility/{facilityId}/heatmap` | `analytics:inventory-health:view` | Staff/Client/SA | Aligned nested `coordinate` & layer hex fields |
| **A. Health & Heatmap** | `GET /api/v1/analytics/inventory-health/facility/{facilityId}/spatial-projection` | `analytics:inventory-health:view` | Staff/Client/SA | Authoritative `facilityEnvelope` geometry |
| **A. Health & Heatmap** | `GET /api/v1/analytics/inventory-health/facility/{facilityId}/hotspots` | `analytics:inventory-health:view` | Staff/SA only | Skipped for Client portal |
| **A. Health & Heatmap** | `GET /api/v1/analytics/inventory-health/facility/{facilityId}/zone-rollups` | `analytics:inventory-health:view` | Staff/SA only | Skipped for Client portal |
| **B. ABC & Migration** | `GET /api/v1/analytics/abc-classification/facility/{facilityId}/summary` | `analytics:inventory-health:view` | Staff/Client/SA | Includes currency partitions & valuation status |
| **B. ABC & Migration** | `GET /api/v1/analytics/abc-classification/facility/{facilityId}/ranked-skus` | `analytics:inventory-health:view` | Staff/Client/SA | Paginated; explicit `CostUnavailable` status |
| **B. ABC & Migration** | `GET /api/v1/analytics/abc-classification/facility/{facilityId}/migration` | `analytics:inventory-health:view` | Staff/Client/SA | Version-to-version promotion/demotion analysis |
| **B. ABC & Migration** | `GET / POST /api/v1/analytics/abc-classification/policy` | `view` / `abc-policy:manage` | Staff/SA | Preserves P751A-F06-R02 client policy compatibility |
| **B. ABC & Migration** | `POST /api/v1/analytics/abc-classification/facility/{facilityId}/calculate-batch` | `analytics:abc-policy:manage` | Staff/SA | Authorized recalculation |
| **C. SKU Velocity** | `GET /api/v1/analytics/sku-velocity/facility/{facilityId}` & `/summary` | `analytics:inventory-health:view` | Staff/Client/SA | 30/90/180/365d observation windows |
| **C. SKU Velocity** | `GET /api/v1/analytics/sku-velocity/facility/{facilityId}/sku/{itemId}/multi-window` | `analytics:inventory-health:view` | Staff/Client/SA | Deterministic seasonal heuristic (non-ML) |
| **C. SKU Velocity** | `GET /api/v1/analytics/sku-velocity/facility/{facilityId}/zones` | `analytics:inventory-health:view` | Staff/SA only | Skipped for Client portal |
| **D. Aging & Dead Stock** | `GET /api/v1/analytics/inventory-aging/facility/{facilityId}/summary` & `/records` & `/dead-stock` | `analytics:inventory-health:view` | Staff/Client/SA | Policy-driven aging + currency partitions |
| **D. Aging & Dead Stock** | `GET /api/v1/analytics/inventory-aging/facility/{facilityId}/sku/{itemId}/lots` | `analytics:inventory-health:view` | Staff/Client/SA | Lot-level drill-down |
| **D. Aging & Dead Stock** | `GET / POST /api/v1/analytics/inventory-aging/policy` | `view` / `inventory-aging:manage` | Staff/SA | Effective policy configuration |
| **D. Aging & Dead Stock** | `POST /api/v1/analytics/inventory-aging/facility/{facilityId}/refresh-snapshot` | `analytics:inventory-aging:manage` | Staff/SA | **New** authorized idempotent snapshot refresh |

---

## 4. Mandatory Backend Correctness Remediations

1. **Authoritative Facility Timezone (`AnalyticsQueryService.cs`, `AnalyticsProjectionService.cs`)**:
   - Replaced hardcoded `FacilityTimezone = "America/Chicago"` in `GetExecutiveOverviewAsync` with authoritative `Facility.Timezone` loaded from `Facilities` (verified `Asia/Kathmandu` for Nepal and `America/New_York` for US).
   - Added `FacilityTimezone` and `FacilityLocalDate` across `UnifiedInventoryHealthDashboardDto`, `InventoryHealthSummaryDto`, `DeadStockAnalysisDto`, `AbcClassificationSummaryDto`, and `InventoryAgingSnapshotRefreshResultDto` without silently reinterpreting existing UTC-bucketed historical snapshots.
2. **Removed Fabricated `10m` Unit-Cost Fallbacks (`AnalyticsProjectionService.cs`, `SkuVelocityClassificationRecord.cs`)**:
   - Removed `: 10m` and `?? 10m` in both `CalculateSkuVelocityAsyncCore` and `CalculateAbcClassificationBatchAsyncCore`.
   - Unpriced SKUs preserve physical unit counts (`UnitsDemanded`, `CurrentOnHandUnits`), receive `AuthoritativeUnitCost = null`, `IsCostUnavailable = true`, `ValuationStatus = "CostUnavailable"`, and preserve `9999.0` operational Days-of-Supply sentinel when stocked with zero demand.
3. **Multi-Currency Valuation & ABC Correctness (`AnalyticsModels.cs`, `AnalyticsProjectionService.cs`, `AnalyticsQueryService.cs`)**:
   - Resolved currency provenance in order: `Item.UnitPriceCurrencyCode` → `Client.Currency` → `Facility.DefaultCurrencyCode` → `"UNSPECIFIED"`.
   - Added `CurrencyValuationPartitionDto`, `EffectiveCurrency`, `IsMixedCurrency`, `CostUnavailableSkuCount`, `HasCompleteValuation`, `ValuationStatus`, and nullable `AuthoritativeTotal*` fields.
   - Mixed-currency scopes (`NPR` + `USD`) are never combined into a single monetary sum; they return `IsMixedCurrency = true`, `AuthoritativeTotal* = null`, `ValuationStatus = "MixedCurrencyPartitioned"`, and separate per-currency partitions.
4. **Deterministic Seasonal Classification (`AnalyticsProjectionService.cs`, `AnalyticsQueryService.cs`)**:
   - Replaced hardcoded `bool isSeasonal = false;` in `CalculateSkuVelocityAsyncCore` with the deterministic 30d/90d/180d multi-window heuristic requiring ≥ 150 days of historical observation evidence.
   - Added `HasSufficientSeasonalHistory` and `SeasonalClassificationMethodology` explicitly documenting `"Rule-Based Multi-Window Heuristic (30d/90d/180d)"` or `"Insufficient Historical Evidence (<150d observation span)"` (never labeled as AI/ML).
5. **Calculation & Freshness Lifecycle (`InventoryAgingAnalyticsController.cs`, `AnalyticsProjectionService.cs`)**:
   - Added `POST /api/v1/analytics/inventory-aging/facility/{facilityId}/refresh-snapshot` gated by `Permissions.Analytics.InventoryAgingManage` + `AnalyticsAuthorization.AuthorizeMutationAsync`, idempotently refreshing `DailyInventoryAgingSnapshot` rows from authoritative `StockOnHand` / `Item` / `Client` / `Location` / `InventoryLot` / `InventoryMovementEventLog`.
   - Fixed a PostgreSQL unique-index version collision in `AllocateScopeVersionWithRetryAsync` when a facility-wide (`ClientId == null`) ABC batch runs after a client-scoped batch.

---

## 5. Verification & CI Evidence

### GitHub Actions CI — Workflow `#464` (Run `48801552440`, Attempt `1`)
- **Verified Implementation SHA:** `b4df2097fd19ee2c15c484d75479f57d10f75d22`
- **Overall Conclusion:** `success` (**3/3 jobs passed on attempt 1**)
  - `.NET Unit & Security Regression Tests` (Job `150040614461`): **PASS** (`1,652 / 1,652`, 0 failed, 0 skipped; +4 new Phase 7.5.1B backend correctness tests over `1,648` baseline)
  - `rollback-retry` (Job `150040613591`): **PASS** (`PG-1` through `PG-136`, including new `PG-136.1` Nepal/US timezones, `PG-136.2` authorized aging refresh + `CostUnavailable` + mixed-currency partitioning, and `PG-136.3` ABC no-`10m`-fallback + mixed-currency partitioning on PostgreSQL 16)
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (Job `150040614330`): **PASS** (`15 / 15`, +2 new Phase 7.5.1B live browser scenarios exercising all 4 tabs, live ABC batch, live aging snapshot refresh, Client portal RBAC, and responsive zero-horizontal-overflow at `1440×900`, `1024×768`, `768×1024`, and `375×812`)

### Local Verification
- `.NET Unit & Security Regression Suite`: **1,652 / 1,652 passed**
- `Phase73PostgresCheck` (with `PG-136`): **Build succeeded, 0 errors**
- Frontend Vitest suite: **144 / 144 passed** (`20 / 20` files; including `3 / 3` in `src/test/inventory-intelligence.test.tsx`)
- Frontend TypeScript & Vite production build (`tsc --noEmit && vite build`): **Succeeded**

---

## 6. Changed Files, Limitations & Stop Gate

- **Backend & Tests:** `AnalyticsModels.cs`, `IAnalyticsProjectionService.cs`, `SkuVelocityClassificationRecord.cs`, `AnalyticsProjectionService.cs`, `AnalyticsQueryService.cs`, `InventoryAgingAnalyticsController.cs`, `DbInitializer.cs`, `Phase751BInventoryIntelligenceCorrectnessTests.cs`, `Phase751BInventoryIntelligencePostgresCheck.cs`, `Program.cs`.
- **Frontend & Tests:** `App.tsx`, `Sidebar.tsx`, `analytics.css`, `inventoryIntelligenceApi.ts`, `components/analytics/*` (9 files), `pages/analytics/*` (5 files), `inventory-intelligence.test.tsx`, `phase751b-live-inventory-intelligence.spec.ts`.
- **Migrations:** Zero new migrations introduced.
- **Remaining Limitations:**
  - Production background scheduling activation for automated nightly aging/ABC calculation remains deferred to Phase 8.
  - Cross-currency FX conversion for consolidated monetary ABC ranking remains partitioned by currency rather than auto-converted until Phase 8 production FX feed activation.
  - Phase 7.5.2 (Workforce, Transportation, Profitability, Monitoring, Decision Intelligence, Product Affinity) has not been started.
- **Repository Preservation:** `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; user-owned local/untracked files (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) preserved untouched; D2/D5 production gates remain disabled.
- **Stop Gate:** Execution stopped at the **Phase 7.5.1B Independent Acceptance Gate**.
