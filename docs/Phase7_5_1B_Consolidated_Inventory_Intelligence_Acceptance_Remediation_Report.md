# Phase 7.5.1B — Consolidated Inventory Intelligence Acceptance Remediation Report (`P751B-F01`–`F07`)

**Status:** Ready for Independent Acceptance Review — Stopped at Phase 7.5.1B Independent Acceptance Gate  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Remediation Baseline:** `b4df2097fd19ee2c15c484d75479f57d10f75d22` (Docs: `4afaf3e87aa814200dab237a4bc4cc92e7ba7574`)  
**CI-Verified Implementation SHA:** `4b415ce5c0a1c537a38bd7b855ea87618b1b15b8`  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Verified CI Run:** GitHub Actions Workflow `#469` · Run `48832727170` · Attempt `1` · **3/3 Jobs Passed**

---

## 1. Executive Summary

All seven consolidated acceptance findings (`P751B-F01` through `P751B-F07`) identified during independent review of Phase 7.5.1B have been resolved together without redesigning accepted architecture, weakening Phase 7.5.1A DB-authoritative security invariants, or introducing unapproved UI frameworks or charting dependencies.

| Finding | Severity | Summary of Resolution | Verification Evidence |
| :--- | :---: | :--- | :--- |
| **`P751B-F01`** | P0 | Mixed-currency monetary ABC classification (`AnnualConsumptionValue`, `WeightedComposite` with `WeightAcv > 0`) now ranks SKUs independently inside currency-specific partitions *before* portfolio stratification; insufficient-valuation SKUs are excluded from monetary ranking (`Rank = 0`, `IsUnrankedMonetary = true`); additive migration `20261211160000_Phase751B_AbcValuationProvenance` persists `currency_code` and `valuation_status`; historical pre-migration rows are never relabeled with current catalog currency (`HistoricalProvenanceUnavailable`, `AuthoritativeTotalPortfolioValue = null`); migration analysis enforces criteria/window/currency compatibility. | `.NET` unit tests (`Phase751BInventoryIntelligenceCorrectnessTests`: 12/12) + PostgreSQL 16 `PG-136.3` |
| **`P751B-F02`** | P1 | Scope-switch isolation across facility, client, observation window, and reporting date: synchronous client reset on facility change, `key={scopeKey}` remounting across all 4 tabs, `AbortController` cancellation on all GETs, and `activeScopeRef` + sequence guards on async effects, SKU/lot drill-downs, and mutations. | Vitest `P751B-F02` delayed-response race test (`inventory-intelligence.test.tsx`: 6/6) + Live Playwright E2E |
| **`P751B-F03`** | P1 | Removed `.catch(() => null)` / `.catch(() => [])` suppression on primary ABC summary/ranked queries; explicitly differentiates `404` empty, `401`/`403` access denied, and `5xx`/network error with working Retry; propagates `window` and `currency` query parameters to summary/ranked/migration endpoints; separates full Pareto dataset (`pageSize=100`, currency-partitioned) from paginated table (`pageSize=20`) with explicit partial/complete portfolio labeling in `ParetoCurveSvg`. | Vitest `P751B-F03` HTTP 500 + Retry + `window=Days90` test + Live Playwright E2E |
| **`P751B-F04`** | P1 | Reporting dates initialize in the active facility's authoritative timezone (`Intl.DateTimeFormat('en-CA', { timeZone })`); removed hardcoded `countryCode === 'NP' ? 'NPR' : 'USD'` fallback in `InventoryAgingTab.tsx`; currency resolves authoritatively from `policy -> summary -> client -> facilityDefaultCurrency` with explicit ISO 4217 configuration requirement when unavailable; verified third-country `DE`/`EUR`/`Europe/Berlin` end-to-end without country-specific branches. | `.NET` `ThirdCountryAndCurrency_GermanyEurEuropeBerlin_WorksWithoutHardcodedCountryBranches` + Vitest `P751B-F04` EUR test |
| **`P751B-F05`** | P0 | `RefreshDailyInventoryAgingSnapshotsAsync` restricts refresh to the facility's current reporting date (rejecting historical/future dates with `ValidationException` / HTTP `400`, preserving historical snapshots), bounds movement evidence by `TimestampUtc <= referenceUtc`, resolves effective `InventoryAgingPolicy` independently per client during facility-wide refresh, validates item/client/facility integrity, and serializes concurrent refreshes with PostgreSQL `pg_advisory_xact_lock` inside EF Core `CreateExecutionStrategy().ExecuteAsync(...)` + per-facility `SemaphoreSlim`. | `.NET` aging historical/future/per-client policy test + PostgreSQL 16 `PG-136.4` (400 rejection + concurrent `Task.WhenAll` refresh) |
| **`P751B-F06`** | P1 | Expanded `e2e-live/phase751b-live-inventory-intelligence.spec.ts` to exercise live backend data, Error & Retry recovery on Health tab, ABC batch + observation-window propagation, live SKU Velocity recalculation + multi-window drill-down, live Aging snapshot refresh + lot drill-down, client & facility switching, Client read-only enforcement + direct HTTP `403` mutation verification, and **all 4 tabs across all 4 viewports** (`1440×900`, `1024×768`, `768×1024`, `375×812`). | Live Backend Playwright E2E job (`15/15` passed in Workflow `#469`) |
| **`P751B-F07`** | P1 | Replaced no-op Health Retry handler with `localRefresh` trigger; added working Retry across all 4 tabs; added explicit `"Facility-Wide (Not Client-Filtered)"` scope badges on `Spatial Hotspots`, `Zone Rollups`, and `Zone-Level Velocity Profiles` when a client filter is active; integrated client-scoped `/turnover` (`overallAnnualizedTurnoverRatio` / `averageDaysOfSupply`) in `SkuVelocityTab`; exposed DB-authorized `POST /api/v1/analytics/sku-velocity/facility/{facilityId}/calculate` and aligned `ZoneVelocityProfileDto` fields with backend contracts. | Vitest `P751B-F07` + PostgreSQL 16 `PG-136.5` (Staff `200`, Client `403`) + Live Playwright E2E |

---

## 2. Additive Database Migration (`P751B-F01`)

- **Migration:** `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261211160000_Phase751B_AbcValuationProvenance.cs`
- **Columns Added to `sku_velocity_classification_records`:**
  - `currency_code` (`character varying(16)`, nullable)
  - `valuation_status` (`character varying(32)`, nullable)
- **Safety & Historical Preservation:** Strictly additive and nullable. Pre-existing historical records remain `NULL` and are surfaced with `ValuationStatus = "HistoricalProvenanceUnavailable"` and `AuthoritativeTotalPortfolioValue = null` rather than being retroactively relabeled with current catalog currencies.
- **Migration Compatibility Fix:** Updated `tests/verification/Phase73PostgresCheck/Td01PostgresCheck.cs` (`PG-133`) to locate `TD01_StockOnHandHandlingUnitUniqueness` by migration name rather than assuming TD-01 is always the final migration in `GetMigrations()`.

---

## 3. Verification Evidence

### 3.1 GitHub Actions CI — Workflow `#469` (Verified on Implementation SHA `4b415ce5c0a1c537a38bd7b855ea87618b1b15b8`)

- **Run ID:** `48832727170` · **Attempt:** `1` · **Conclusion:** `success` (3/3 jobs passed)
- **`.NET Unit & Security Regression Tests`** (Job `150151174358`): **`success`** — **1,660 / 1,660 passed** (`0 failed`, `0 skipped`, up from `1,652`)
- **`rollback-retry` (PostgreSQL 16 + EF Core Migrations + `PG-1`..`PG-136`)** (Job `150151173332`): **`success`** — All PostgreSQL checks including `PG-133` (TD-01 pre-flight) and `PG-136` (Phase 7.5.1B multi-currency ABC partitioning, migration compatibility, aging historical/future rejection, concurrent advisory-lock refresh, and velocity batch RBAC) passed.
- **`MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)`** (Job `150151174138`): **`success`** — **15 / 15 passed** across all live browser scenarios including all 4 Inventory Intelligence tabs at `1440×900`, `1024×768`, `768×1024`, and `375×812`.

### 3.2 Local Frontend & Backend Verification

- **`.NET` Full Unit & Security Suite:** `1,660 / 1,660 passed` (`0 failed`, `0 skipped`)
- **`Phase73PostgresCheck` Build:** `0 errors`
- **Frontend TypeScript (`tsc --noEmit`) & Production Build (`vite build`):** `0 errors`
- **Frontend Vitest Suite:** `147 / 147 passed` (including `6 / 6` in `src/test/inventory-intelligence.test.tsx`, up from `144`)

---

## 4. Commit & Repository Integrity Summary

- **Remediation Commits on `feature/phase-7-enterprise-frontend`:**
  1. `dfadfbce4c4cc002a93d15934d5e2349b70357e3` — Consolidated backend, additive migration, frontend, unit, PostgreSQL, and Playwright remediation (`P751B-F01`–`F07`).
  2. `7d42d6ebdac765435ffd96e7e182e3b826b20a9c` — Aligned `InventoryTurnoverAnalysisDto` (`overallAnnualizedTurnoverRatio`) and `ZoneVelocityProfileDto` fields with live backend DTOs.
  3. `669f18c9230dc33cdb0a77167c5459812abb93cf` — Wrapped PostgreSQL advisory-lock transaction in `RefreshDailyInventoryAgingSnapshotsAsync` inside EF Core `CreateExecutionStrategy().ExecuteAsync(...)` for `NpgsqlRetryingExecutionStrategy` compatibility.
  4. `4b415ce5c0a1c537a38bd7b855ea87618b1b15b8` — Fixed `Td01PostgresCheck` (`PG-133`) to resolve `TD01_StockOnHandHandlingUnitUniqueness` by migration name.
- **`main` and `origin/main`:** Unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- **User-Owned Artifacts Preserved Untouched:** `Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, and `mapnav/`.
- **External Production Integration Gates (D2/D5):** Remain disabled.
- **Stop Gate:** Execution stopped at the **Phase 7.5.1B Independent Acceptance Gate**. Phase 7.5.2 and Phase 8 have not been started.
