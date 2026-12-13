# Phase 7.5.4 — Consolidated Transportation & Carrier Analytics Acceptance Remediation Report (`P754-F01`–`P754-F07`)

**Status:** Submitted for Independent Acceptance Review (3/3 GitHub Actions CI GREEN)  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Baseline:** Implementation `367fcedc2419914dde7b527dc521e7a6491e58c9` / Documentation `a77d4e2f48f779bd888363b919b21cec3c9b2f79`  
**CI-Verified Remediation Implementation SHA:** `275e36828828601900a80501bf1ca4142ec3ebd4`  
**GitHub Actions CI Evidence:** Workflow **#517**, Run **`49127750588`**, Attempt **1** — **3 / 3 jobs passed (`success`)**  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged)  
**New Database Migrations:** Zero (`0`)

---

## 1. Executive Summary

All seven consolidated Phase 7.5.4 acceptance findings (`P754-F01` through `P754-F07`) have been resolved together without introducing new migrations, weakening existing security boundaries, or breaking accepted operational/MDM functionality:

| Finding | Summary of Resolution | Verification Evidence |
| :--- | :--- | :--- |
| **`P754-F01`** | Removed hardcoded country weekend assumptions from analytical transportation SLA evaluation (`requireAuthoritativeCalendar: true` in `WorkingCalendarService` & `TransportationProjectionService`). Distinguished absent `CutoffTimeZone` from explicit `"UTC"`, preserved `CalendarDays` without requiring a business calendar, and failed closed (`MISSING_BUSINESS_CALENDAR`, `MISSING_TIMEZONE`, `INVALID_TIMEZONE`) while preserving actual shipment dispatch/delivery evidence. | `Phase754TransportationAnalyticsTests.P754_MultiCountrySlaCalendar_NepalSaturdayOnly_UsDst_Germany_AndCarrierWideFallbackOrigin`, `Mdm14CalendarsAndBikramSambatTests` (79/79 targeted pass) |
| **`P754-F02`** | Eliminated default `isOnTime = true` / `isFirstAttempt = true` / `1.0m` fabrication in `TransportationProjectionService.ProcessShipmentDeliveredAsync`. Added nullable-outcome overloads to `DailyCarrierPerformanceRecord` & `LaneTransitSummary`. Rejected negative transit intervals in `CarrierSlaComplianceRecord.RecordDelivery` (returning `null` rather than clamping to `0`). Aligned `CarrierScorecardService` and `TransportationIntelligenceService` identically on `OnTime`/`Late`/`UnknownSla`, `FirstAttemptEligible`/`Success`/`Failure`/`Unknown`, and non-negative transit observations. | `P754_F02_MissingCompliance_NegativeTransit_AndOverviewScorecardParity`, `PG-139.7` |
| **`P754-F03`** | Refactored `TransportationIntelligenceService.GetTransportationFreightSummaryAsync` so expected, estimated, actual, reconciled, and accessorial amounts are partitioned strictly by **each component's own validated active currency** (never assigned wholesale to `primaryRec.Currency`). Preserved independently valid components when another component has missing/invalid currency, distinguished explicit `0.00` from unavailable `null` on partition totals, and distinguished physical `ShipmentCount` from `MonetaryComponentCount` / `ActualCostedShipmentCount` / `ExpectedCostedShipmentCount`. | `P754_MultiCurrencyFreight_NativePartitions_ApprovedFx_MissingFx_CurrencyMismatch_AndZeroVsMissing`, `P754_F03_F04_F05_*`, `transportation-intelligence.test.tsx`, `phase754-live-transportation-intelligence.spec.ts` |
| **`P754-F04`** | Replaced raw `CarrierRateAgreement.BaseRate` fallback with authoritative shipment-scoped rating (`ResolveContractedExpectedFreight`) calling `CarrierRateAgreement.CalculateRating(...)` with strict client isolation (never applying Client A's private agreement to Client B), facility scope, service-level, geographic selectors, effective timestamp, and billable weight/piece evidence. Missing rating inputs fail closed to `null` (`UnavailableIncompleteRatingInputs`). Documented `DisplayComparisonTolerance = 0.01m` as an analytical display indicator only. | `P754_F03_F04_F05_SameShipmentCrossCurrency_AuthoritativeRating_ClientAgreementIsolation_AndEmptyCurrencyMasterFailClosed` |
| **`P754-F05`** | Removed all `activeCurrencies.Count > 0` empty-`CurrencyMaster` bypasses in `TransportationIntelligenceService`. Enforced fail-closed ISO-4217 + active `CurrencyMaster` validation on every monetary component and reporting currency. Removed silent `"USD"` fallback in `TransportationProjectionService.GetOrCreateFreightCostSummaryAsync`. Audited `FreightReconciliationService.NormalizeCurrency` (uses authoritative `_fxRateProvider.GetHistoricalExchangeRate` without silent USD relabeling). | `P754_F03_F04_F05_*` (empty `CurrencyMaster` fail-closed assertion) |
| **`P754-F06`** | Added dedicated mutation permission `Permissions.Analytics.TransportationManage` (`analytics:transportation:manage`), enforced on `POST /api/v1/analytics/transportation/recalculate` and gated in `TransportationIntelligencePage.tsx` (hiding Recalculate for read-only `TransportationView` Staff). Rejected unsupported client-scoped recalculation (`400 BadRequest`). Replaced global `ReplayTransportationProjectionsFromDurableStoresAsync(sourceStreamId: null, ...)` with strictly facility-scoped transactional recalculation under `pg_advisory_xact_lock`, rebuilding `DailyCarrierPerformanceRecords` and `LaneTransitSummaries` strictly `WHERE FacilityId == facilityId`, preserving immutable historical SLA snapshots, leaving other facilities untouched, and never touching global checkpoints or deduplication tables. | `P754_F06_ScopedRecalculation_FacilityIsolation_ImmutableHistoricalSla_AndGlobalCheckpointPreservation`, `PG-139.5`–`PG-139.6`, `phase754-live-transportation-intelligence.spec.ts` |
| **`P754-F07`** | Expanded unit tests (`1,703/1,703`), PostgreSQL 16 verification (`PG-139.1`–`PG-139.7`), Vitest (`23/23` files, `165/165` tests), and live Playwright E2E (`18/18` specs) covering `>= 30` reliable transit distribution, `< 30` insufficient sample, same-shipment USD expected + NPR actual partitions, approved FX & `FxUnavailable`, authorized scoped UI recalculation + Facility B sentinel isolation, read-only `TransportationView` `403`, live DB permission revocation, and 4-viewport responsiveness. | GitHub Actions CI Workflow **#517** (`49127750588`) |

---

## 2. Verification Matrix

| Suite | Result | Scope / Notes |
| :--- | :--- | :--- |
| **GitHub Actions — `.NET Unit & Security Regression Tests`** | **PASS** (`1,703 / 1,703`) | Job `151123402016` — all new `P754-F01`–`F06` regressions + existing MDM/Analytics/Security suites |
| **GitHub Actions — `rollback-retry` (PostgreSQL 16 + Redis 7)** | **PASS** (`PG-1`–`PG-139.7`) | Job `151123402326` — real PostgreSQL advisory-locked concurrent recalculation, Facility B isolation, read-only `403`, client-scope `400`, live DB revocation, overview vs scorecard parity |
| **GitHub Actions — `MDM-2.6 Live Backend Playwright E2E`** | **PASS** (`18 / 18`) | Job `151123402302` — live browser multi-country NP/NPR & US/USD, `n >= 30` reliable vs `< 30` insufficient sample, same-shipment USD expected + NPR actual partitions, live UI scoped recalculation + Facility B isolation, read-only `403`, live DB revocation, 4 viewports |
| **Local Frontend Vitest & Production Build** | **PASS** (`23 / 23` files, `165 / 165` tests) | `npx tsc --noEmit`, `npx vitest run`, `npm run build` (`vite build`) all succeeded cleanly |

---

## 3. Repository & Boundary Compliance

- `main` and `origin/main` remain strictly unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- User-owned local/untracked files (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) were preserved untouched and excluded from all commits.
- External production connector gates remain disabled; analytical reconciliation remains strictly read-only and never mutates billing invoices or financial ledgers.
- Phase 7.5.5 and Phase 8 have **not** been started. Execution stops here at the **Phase 7.5.4 Independent Acceptance Gate**.
