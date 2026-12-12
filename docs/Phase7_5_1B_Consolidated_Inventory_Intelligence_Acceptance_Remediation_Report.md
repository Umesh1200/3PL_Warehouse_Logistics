# Phase 7.5.1B — Consolidated Inventory Intelligence Acceptance Remediation Report (`P751B-F01`–`F07`)

**Status:** Formally Accepted & Closed (`P751B-F01`–`F07`, `F01-R01`, `F04-R01`, `F05-R01`, `F06-R01`, `F01-R01-T01`) — Phase 7.5.2 Execution Authorized  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Remediation Baseline:** `b4df2097fd19ee2c15c484d75479f57d10f75d22` (Docs: `4afaf3e87aa814200dab237a4bc4cc92e7ba7574`)  
**Previous CI-Verified Implementation SHAs:** `4b415ce5c0a1c537a38bd7b855ea87618b1b15b8` (Workflow `#469`), `057c6859c1691798e8774205f0c4c2ee70b250dd` (Workflow `#473`)  
**Terminal CI-Verified Implementation SHA (`P751B-F01-R01-T01`):** `af7b6f481bb2faed8e76bfc3e8f91c14bccd9c04`  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Terminal Verified CI Run:** GitHub Actions Workflow `#477` · Run `48957385723` · Attempt `1` · **3/3 Jobs Passed**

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
- **Stop Gate:** Execution stopped at the **Phase 7.5.1B Final Residual Acceptance Gate**. Phase 7.5.2 and Phase 8 have not been started.

---

## 5. Targeted Final Residual Acceptance Closure (`F01-R01`, `F04-R01`/`F05-R01`, `F06-R01`)

### 5.1 `P751B-F01-R01` — Authoritative Valuation Input Provenance

- **Additive Nullable Migration:** `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261212100000_Phase751B_ValuationInputProvenance.cs`
  - Added nullable `unit_cost_currency_code` (`character varying(16)`) to `inventory_movement_event_logs`.
  - Added nullable `authoritative_unit_cost` (`numeric(18,4)`) to `sku_velocity_classification_records`.
  - Zero destructive operations and zero speculative backfill of historical rows.
- **`CatalogUnitPrice` vs. Movement-Cost Separation (`AnalyticsProjectionService.cs`):**
  - Under `InventoryValuationBasis.CatalogUnitPrice`, demand valuation strictly uses `unitsDemanded * item.UnitPrice` and authoritative catalog currency provenance (never preferring historical movement `TotalCostValue`).
  - Under movement-cost bases (`UnitCost`, `StandardCost`, `MovingAverageCost`, `FifoCost`), priced canonical demand logs must carry unambiguous event-time `UnitCostCurrencyCode`. Historical movement logs with `UnitCostCurrencyCode = NULL` or conflicting currencies are never relabeled using current item/client/facility currency; they are marked `ValuationStatus = "MovementCurrencyUnavailable"` and excluded from monetary ranking (`Rank = 0`, `IsUnrankedMonetary = true`, `AuthoritativeUnitCost = null`, `AuthoritativeAnnualizedValue = null`), while physical-unit/frequency criteria (`UnitVelocity`, `PickFrequency`, `OrderLineContribution`) continue to rank normally.
  - Event-time currency provenance is propagated through `POST /api/v1/analytics/sku-velocity/movement-events` (`ProcessInventoryMovementEventRequest.UnitCostCurrencyCode`) and `ProcessInventoryMovementEventAsyncCore`.
- **Persisted Classification Reads (`AnalyticsQueryService.cs`):**
  - `GetAbcRankedSkusAsync` returns the calculation's persisted `AuthoritativeUnitCost` rather than substituting current `item.UnitPrice`. Legacy pre-migration records without persisted valuation status return `ValuationStatus = "HistoricalProvenanceUnavailable"` and null authoritative monetary fields.
- **Additional Facility Isolation Fix Caught by Live E2E (`AnalyticsProjectionService.cs`):**
  - Facility-wide ABC batch calculation (`clientId == null`) now scopes candidate active items to clients with active, non-revoked `ClientFacilityAccess` at `facilityId`, preventing cross-facility SKU leakage during multi-country facility switches.
  - `AbcClassificationTab.tsx` retains `knownCurrencies` in state so selecting a single currency partition (`NPR`) keeps the currency partition selector mounted for switching back to `All Partitions` or `USD`.

### 5.2 `P751B-F04-R01` / `P751B-F05-R01` — Canonical Snapshot Date Semantics

- **Canonical Contract Adopted:** **Canonical UTC Snapshot Date Identity (`SnapshotDateUtc`) + Separate Truthful Facility-Local Reporting Date Metadata (`FacilityLocalDate` + `FacilityTimezone`).**
- **Backend Enforcement (`AnalyticsProjectionService.cs`):**
  - Added controllable clock seam (`Func<DateTime>? utcNowProvider = null`, defaulting to `DateTime.UtcNow`) for deterministic boundary testing.
  - `RefreshDailyInventoryAgingSnapshotsAsync` strictly requires `asOfDateUtc.Value.Date == todayUtc` (`DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc)`). Any alternate date — including a facility-local date that differs from UTC across midnight or DST — is rejected with `ValidationException` (HTTP `400`), preventing overwrite of yesterday's historical UTC snapshot or duplicate logical reporting periods.
  - Returns both canonical `SnapshotDateUtc` and truthful `FacilityLocalDate` computed in the facility's authoritative IANA timezone (`Asia/Kathmandu` UTC+05:45, `America/New_York` DST/EDT, `Europe/Berlin` CET/CEST).
- **Frontend Alignment (`InventoryIntelligencePage.tsx`, `AnalyticsFilterBar.tsx`, `InventoryAgingTab.tsx`):**
  - `asOfDate` initializes and resets to `getCanonicalUtcDateIso()` (`YYYY-MM-DD` UTC).
  - Date picker is truthfully labeled **`Snapshot Date (UTC)`**, while the facility context pill displays the separate facility-local civil date (`Local: YYYY-MM-DD`) alongside the IANA timezone.
- **Boundary & Historical Preservation Evidence:**
  - `.NET` unit test `InventoryAgingSnapshotRefresh_CanonicalUtcIdentity_RejectsAlternateLocalDateAcrossNepalDstAndBerlinBoundaries` verifies Nepal UTC+05:45 (`2026-12-11T19:30:00Z`), US EDT spring-forward (`2026-03-09T02:30:00Z` preserving pre-existing `2026-03-08` UTC snapshot), and `Europe/Berlin` CEST (`2026-07-15T22:30:00Z`).
  - PostgreSQL 16 `PG-136.4` seeds a pre-existing yesterday UTC snapshot (`Qty = 77`), verifies HTTP `400` rejection on yesterday and tomorrow refresh requests, and asserts the historical row remains untouched (`Qty == 77`) alongside concurrent `Task.WhenAll` advisory-lock refresh safety.

### 5.3 `P751B-F06-R01` — Deterministic Live-Browser Verification

- **Endpoint & Fixture Corrections (`e2e-live/phase751b-live-inventory-intelligence.spec.ts`):**
  - Fixed `/movement-event` to the committed **`POST /api/v1/analytics/sku-velocity/movement-events`** endpoint with valid `ProcessInventoryMovementEventRequest` payloads (`eventId`, `sequenceNumber`, `eventType: 6` (`OutboundPick`), `unitCostCurrencyCode`, `isCanonicalDemand: true`), asserting **HTTP `202 Accepted`** on every ingestion call.
  - Every required fixture setup call asserts HTTP success (`200`/`201`/`202`). All conditional skipping (`if (row.isVisible())`, `if (optCount > 1)`) has been removed.
- **Actual Facilities & Workflows Exercised in Live CI:**
  - **Nepal Facility:** Dynamically provisioned `FAC-KTM751B-{suffix}` (`NP`, `Asia/Kathmandu`, `NPR`) with two authorized clients (`Nepal Alpha Traders` in `NPR` with `SKU-NP-ALPHA-{suffix}` / `LOT-NP-ALPHA-{suffix}`, and `Nepal Beta Exports` in `USD` with `SKU-NP-BETA-{suffix}` / `LOT-NP-BETA-{suffix}`).
  - **US Facility:** Seeded `FAC-ORD1` (`US`, `USD`) with isolated client `US Gamma Supply` (`USD`, `SKU-US-GAMMA-{suffix}` / `LOT-US-GAMMA-{suffix}`).
  - **Live Assertions Verified:** Nepal `NPR`/`USD` mixed-currency partitions, Health Error (`500`) & Retry recovery, two-client switching with delayed obsolete-response isolation (`page.route` holding Alpha while switching to Beta), ABC batch calculation + currency partition filter + `window=Days30` propagation, SKU Velocity recalculation + mandatory `sku-multiwindow-drilldown` for `SKU-NP-ALPHA`, Aging snapshot refresh + mandatory `lot-aging-drilldown` for `LOT-NP-ALPHA`, facility switch to `FAC-ORD1` asserting `SKU-US-GAMMA` presence and `SKU-NP-ALPHA` absence, Client portal read-only + direct HTTP `403` mutations, live Driver user (`drv.p751b.{suffix}@3pllogistics.com`) UI denial (`inventory-intelligence-driver-denied`) + direct HTTP `403`, and all 4 tabs across all 4 viewports (`1440×900`, `1024×768`, `768×1024`, `375×812`).

### 5.4 Final Verification Evidence & Commit Inventory

- **Final CI-Verified Implementation SHA:** `057c6859c1691798e8774205f0c4c2ee70b250dd`
- **GitHub Actions Workflow `#473` · Run `48929811615` · Attempt `1` · 3/3 Jobs Passed:**
  - `.NET Unit & Security Regression Tests` (`150489037361`): **`success`** — **1,664 / 1,664 passed** (`0 failed`, `0 skipped`, up from `1,660`)
  - `rollback-retry` (`150489037133`): **`success`** — `PG-1` through `PG-136` passed on PostgreSQL 16 (including migration `20261212100000_Phase751B_ValuationInputProvenance`)
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`150489037392`): **`success`** — **15 / 15 passed**
- **Local Frontend Verification:** `tsc --noEmit && vite build` (**0 errors**), Vitest (**148 / 148 passed**, including `7 / 7` in `src/test/inventory-intelligence.test.tsx`, up from `147`).
- **Residual Commits on `feature/phase-7-enterprise-frontend`:**
  1. `a2d03a8f8b3b4cf249b00f9eda5592eeb720638b` — Core `F01-R01`, `F04/F05-R01`, `F06-R01` implementation, additive migration `20261212100000_Phase751B_ValuationInputProvenance`, unit, PG-136, Vitest, and Playwright updates.
  2. `356cca008f6e71537cebc783597f710669529bc3` — Event-time currency propagation on movement ingestion, legacy Phase 6.3 ABC test fixture updates, and persistent ABC currency partition dropdown.
  3. `057c6859c1691798e8774205f0c4c2ee70b250dd` — Facility-scoped candidate item filtering in facility-wide ABC batch calculation (`ClientFacilityAccess`).
- **Remaining Verification Limitations:** Live browser verification executed in GitHub Actions Linux Chromium against PostgreSQL 16 + Redis 7; interactive Visual Studio 2026 IDE debugging/HMR remains deferred to manual developer UAT.
- **Repository Preservation:** `main` and `origin/main` preserved unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`; user-owned files (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) untouched; D2/D5 production gates remain disabled.

---

## 6. Terminal Valuation Provenance Closure (`P751B-F01-R01-T01`)

### 6.1 Authoritative Event-Time Movement Currency Contract

- **Zero Processing-Time Master-Data Derivation (`AnalyticsProjectionService.cs`):**
  - Removed the `Item`/`Client`/`Facility` fallback lookup inside `ProcessInventoryMovementEventAsyncCore`.
  - Projection processing and replay now persist **strictly** the explicitly supplied event-time `unitCostCurrencyCode` (normalized to uppercase ISO 4217) or `NULL` when omitted — never deriving missing currency from current mutable master-data configuration.
  - Movement-cost ABC classification continues to return `ValuationStatus = "MovementCurrencyUnavailable"` (`Rank = 0`, `IsUnrankedMonetary = true`) for movement logs lacking currency provenance while preserving physical criteria and `CatalogUnitPrice` valuation.
- **Durable Journal Capture & PostgreSQL Replay Integrity (`AnalyticsProjectionService.Journal.cs`):**
  - Added `typeof(InventoryMovementEventLog)` to `EffectTypes[SkuVelocityProjection]` so `JournalIngestAsync` captures complete movement-event effects (including `UnitCostCurrencyCode`) into `AnalyticsIngestionJournal.EffectsJson` alongside `ArgumentsJson`.
  - Normalized `AnalyticsIngestionJournal.EffectiveAtUtc` to PostgreSQL microsecond precision (`Ticks - (Ticks % 10)`) before computing `PayloadHash`, preventing `.NET` 100ns tick vs. PostgreSQL 1µs truncation mismatches during `RestoreJournalAsync`.
  - Journal replay (`ProjectionReplayMode.FromBeginning`) deterministically restores original event-time currencies (`NPR`) and `NULL` provenance even after `Item`, `Client`, and `Facility` currencies are mutated.
- **HTTP Currency Validation & External Provenance Labeling (`AnalyticsAuthorization.cs`, `SkuVelocityAnalyticsController.cs`):**
  - `ValidateMovementEventResourcesAsync` validates explicitly supplied `UnitCostCurrencyCode` against `Iso4217Currencies.Validate(...)` and active `CurrencyMaster` rows (`IsActive == true`), rejecting invalid (`FAKE`), inactive (`GBP` when inactive), or zero-cost currency declarations with HTTP `400 BadRequest` (`ValidationException`).
  - Preserves `EXT-HTTP:` external provenance prefix on `ReferenceNumber` and returns `"provenance": "ExternalHttpDeclared"` on HTTP `202 Accepted` responses so externally declared movement costs/currencies are never misrepresented as independently verified internal financial postings.
- **Zero New Migrations:** Existing nullable provenance columns (`unit_cost_currency_code` and `authoritative_unit_cost`) were sufficient; no migration was added.

### 6.2 Terminal Regression & CI Verification Evidence

- **Terminal CI-Verified Implementation SHA:** `af7b6f481bb2faed8e76bfc3e8f91c14bccd9c04`
- **GitHub Actions Workflow `#477` · Run `48957385723` · Attempt `1` · 3/3 Jobs Passed:**
  - `.NET Unit & Security Regression Tests` (`150578449100`): **`success`** — **1,668 / 1,668 passed** (`0 failed`, `0 skipped`, up from `1,664`), including 4 new `P751B-F01-R01-T01` tests in `Phase751BInventoryIntelligenceCorrectnessTests.cs` (delayed NPR processing after USD catalog change, null currency preservation + `MovementCurrencyUnavailable`, journal replay after EUR catalog change, and HTTP invalid/inactive/zero-cost currency validation + `EXT-HTTP:` provenance).
  - `rollback-retry` (`150578448853`): **`success`** — `PG-1` through `PG-136` passed on PostgreSQL 16, including `PG-136.6` (HTTP `400` on invalid `FAKE` & inactive `GBP`, HTTP `202` on valid `NPR` & omitted `null`, and PostgreSQL `RestoreJournalAsync` replay stability after mutating item currency to `USD`).
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`150578449161`): **`success`** — **15 / 15 passed**.
- **Preserved Frontend Baseline:** `tsc --noEmit && vite build` (**0 errors**), Vitest (**148 / 148 passed**), untouched by this backend-only terminal closure.
- **Terminal Commits on `feature/phase-7-enterprise-frontend`:**
  1. `6ae1e362be86425e638b7013c37aaba4e50eb193` — `P751B-F01-R01-T01` core fix (removed processing-time currency derivation, added `InventoryMovementEventLog` to journal effects, added HTTP currency validation + external provenance, and added unit & `PG-136.6` regressions).
  2. `77ccc313ba80f0abc1472e7a344fc045ab16fa0a` — Reused DI `DbContextOptions<ApplicationDbContext>` (with snake_case naming) in `PG-136.6` replay verification.
  3. `af7b6f481bb2faed8e76bfc3e8f91c14bccd9c04` — Normalized `AnalyticsIngestionJournal.EffectiveAtUtc` to microsecond precision before hashing for PostgreSQL replay integrity.
- **Formal Acceptance & Closure:** Phase 7.5.1B — Shared Analytics UI Kit & Inventory Intelligence has passed independent acceptance review and is **formally accepted and closed** at implementation SHA `af7b6f481bb2faed8e76bfc3e8f91c14bccd9c04` (Documentation HEAD `63ba96ad2fe48b59d6d5063ba1f4567f4846593d`, GitHub Actions Workflow `#477` · Run `48957385723` · Attempt `1` · 3/3 passed).
  - **All Accepted Findings:** `P751B-F01`–`F07`, `P751B-F01-R01`, `P751B-F04-R01`, `P751B-F05-R01`, `P751B-F06-R01`, and `P751B-F01-R01-T01`.
  - **Preserved Limitations:** Unknown historical movement currency remains unknown (`NULL` / `MovementCurrencyUnavailable`); externally declared HTTP monetary evidence (`EXT-HTTP:` / `ExternalHttpDeclared`) is never represented as independently verified internal financial evidence.
  - **Next Authorized Stage:** Phase 7.5.2 — Space Utilization, Slotting Optimization & Product Affinity.



