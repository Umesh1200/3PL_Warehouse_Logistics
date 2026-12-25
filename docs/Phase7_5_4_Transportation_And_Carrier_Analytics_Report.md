# Phase 7.5.4 — Transportation & Carrier Analytics Implementation Report

**Status:** Pending Independent Acceptance Gate (Implementation & CI 3/3 GREEN)  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Accepted Baseline (Phase 7.5.3 Closed):** `edbcb9bb11a48330cc2c2bcaf814cc5ea8b28f41` / Docs `b41c89a5a51e8004ac10d865b439aa3e71d68590`  
**CI-Verified Implementation SHA:** `367fcedc2419914dde7b527dc521e7a6491e58c9` (core `c68ff220f247bcc7e45040fa557159dda26254c6`, CI alignment `d0aa9d0f7667c42ecad90dc444fff31785d4bb53` + `367fcedc2419914dde7b527dc521e7a6491e58c9`)  
**Verified GitHub Actions CI:** Workflow **#513**, Run **`49118856995`**, Attempt **1** — **3/3 Jobs Passed**  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged)  
**New Database Migrations:** **0** (reused existing MDM, FX, CurrencyMaster, SLA compliance, and carrier cost persistence)

---

## 1. Executive Summary

Phase 7.5.4 delivers the integrated **Transportation & Carrier Intelligence** module inside `src/UI/Nexus3PLFrontend` at `/app/analytics/transportation`, backed by live, multi-country, DB-authoritative backend calculations (`ITransportationIntelligenceService`, `IWorkingCalendarService`, `ICarrierScorecardService`, `IFreightCostVarianceService`, `IFreightReconciliationService`, `IClaimsReadinessService`).

### Verification Summary

| Suite / Gate | Result | Details |
|---|---|---|
| **GitHub Actions Workflow #513 (Run `49118856995`, Attempt 1)** | **3/3 PASSED** | Executed on `367fcedc2419914dde7b527dc521e7a6491e58c9` |
| `.NET Unit & Security Regression Tests` (`151095282216`) | **PASSED** | **1,700 / 1,700** passed (0 failed, 0 skipped), including `Phase754TransportationAnalyticsTests` (3/3), `TransportationAnalyticsApiTests` (58/58), and `Phase751AAnalyticsSecurityFoundationTests` (12/12) |
| `rollback-retry` PostgreSQL 16 Verification (`151095281932`) | **PASSED** | **PG-1 through PG-139.5** passed (`Phase754TransportationAnalyticsPostgresCheck.cs`) |
| `MDM-2.6 Live Backend Playwright E2E` (`151095282210`) | **PASSED** | **18 / 18** live browser + PostgreSQL 16 + Redis 7 scenarios passed, including `phase754-live-transportation-intelligence.spec.ts` |
| Frontend `tsc --noEmit` + `vite build` + Vitest | **PASSED** | **0 TypeScript errors**, clean production bundle, **23/23 test files (164/164 tests)** passed including `transportation-intelligence.test.tsx` (5/5) |

---

## 2. Integrated Navigation, Routes & Frontend Components

- **Route:** `/app/analytics/transportation` wired in `src/UI/Nexus3PLFrontend/src/App.tsx` inside `<ProtectedRoute><AppShell>`.
- **Sidebar Navigation:** Added **Transportation & Carrier Analytics** under **INTELLIGENCE & OVERSIGHT** in `src/UI/Nexus3PLFrontend/src/components/layout/Sidebar.tsx` (`allowedUserTypes: [UserType.Staff, UserType.Client]`, permissions: `analytics:transportation:view`, `analytics:transportation:claims:view`, `analytics:transportation:financial:view`).
- **Reused Enterprise Components:** `AppShell`, `AuthContext`, `FacilityContext`, `PermissionGuard`, `apiClient`, `AnalyticsFilterBar`, `AnalyticsKpiCard`, `FreshnessBadge`, `HorizontalBarChart`, `AnalyticsMethodologyNotice`, `AnalyticsLoadingState`, `AnalyticsEmptyState`, `AnalyticsErrorState`, `.currency-partition-grid` CSS design tokens (zero Tailwind, zero external charting dependencies).
- **New Reusable & Module Components:**
  - `src/components/analytics/PercentileRangeChartSvg.tsx` — accessible pure-SVG empirical percentile range visualization (`P50/P75/P90/P95`, explicitly distinguished from a quartile box plot) with Chart/Table toggle and `< 30` insufficient-sample warning.
  - `src/services/transportationIntelligenceApi.ts` — typed `apiClient` bindings with `AbortSignal` support.
  - `src/pages/analytics/Transportation/TransportationIntelligencePage.tsx` — scope-keyed remounting (`facilityId:clientId:windowDays`), early Driver `403` guard (zero API calls), and 4 integrated tabs:
    1. `TransportationOverviewTab.tsx` — lifecycle KPIs, OTDR/FADR, daily throughput trends, service-level breakdown, carrier snapshot, and Staff-only projection recalculation.
    2. `CarrierPerformanceTab.tsx` — dynamic MDM carrier scorecard comparison and live carrier/service-level drill-down.
    3. `TransitExceptionsTab.tsx` — `PercentileRangeChartSvg`, 5-bucket transit histogram, delivery exception intelligence, and claims readiness checklist (surfacing `"Unavailable — Declared goods valuation not captured"`).
    4. `FreightCostsReconciliationTab.tsx` — Staff-only multi-currency native freight partitions, optional reporting-currency FX conversion (`NPR`/`USD`/`EUR`), expected vs estimated vs actual vs reconciled breakdown, and read-only shipment reconciliation ledger.

---

## 3. Transportation & Freight API Integration Matrix

| Method & Route | Permission | Allowed Principals | Scope & Behavior |
|---|---|---|---|
| `GET /api/v1/analytics/transportation/overview` | `analytics:transportation:view` | Staff, Client (own tenant only) | Facility/client overview, lifecycle counts, OTDR/FADR, daily trends, carrier scorecards, service-level breakdown |
| `GET /api/v1/analytics/transportation/carriers/{code}/scorecard` | `analytics:transportation:view` | Staff, Client (own tenant only) | Detailed carrier scorecard, empirical percentiles, sample size & reliability |
| `GET /api/v1/analytics/transportation/carriers/{code}/transit-time-distribution` | `analytics:transportation:view` | Staff, Client (own tenant only) | Empirical P50/P75/P90/P95 and 5-bucket transit histogram (`<1d`..`>5d`) |
| `GET /api/v1/analytics/transportation/carriers/{code}/exceptions` | `analytics:transportation:view` | Staff, Client (own tenant only) | Exception counts, categories, attributions, and average resolution hours |
| `GET /api/v1/analytics/transportation/facilities/{id}/claims-readiness` | `analytics:transportation:claims:view` | Staff, Client (own tenant only) | Paginated claims-readiness assessments with explicit valuation unavailability |
| `GET /api/v1/analytics/transportation/freight/summary` | `analytics:transportation:financial:view` | **Staff only (`allowClient: false`)** | Native-currency freight partitions, VerifiedApproved FX conversion, carrier breakdowns, reconciliation ledger |
| `POST /api/v1/analytics/transportation/recalculate` | `analytics:transportation:view` | **Staff only (`allowClient: false`, `isMutation: true`)** | PostgreSQL `pg_advisory_xact_lock` projection replay; rejects future UTC dates |
| Existing `GET carriers/{code}/freight/*` & `shipments/{id}/financial-reconciliation` | `analytics:transportation:financial:view` | Preserved Phase 7.5.1A contract | Strictly SQL-confined by `TransportationAnalyticsAuthorization` |

---

## 4. KPI Definitions, Transit Statistics, Multi-Country SLA & Freight Currency Provenance

- **KPI Eligibility & Definitions:**
  - `OTDR = OnTimeCount / (OnTimeCount + LateCount) * 100`. Undelivered shipments (`Pending`, `InTransit`) and deliveries with unknown SLA outcome (`IsOnTime == null`) are excluded from the denominator and never scored as late. Returns `null` (`"Not available"`) when denominator is 0.
  - `FADR = FirstAttemptSuccessCount / FirstAttemptEligibleCount * 100` (attempt-tracked deliveries only).
  - `TransitTime`: non-negative elapsed days `(DeliveredAtUtc - DispatchedAtUtc)` excluding negative or missing timestamps (`ExcludedInvalidTransitCount`); linear-interpolation percentiles `P50/P75/P90/P95`; statistical reliability requires `SampleSize >= 30`.
- **Multi-Country SLA & Working-Calendar Correctness:**
  - Extended `IWorkingCalendarService.CalculateCommittedDeliveryDateUtcAsync` with `fallbackOriginFacilityId` so carrier-wide SLA policies (`OriginFacilityId == null`) inherit the shipment's origin facility timezone, `FacilityCalendar` (including Nepal `Asia/Kathmandu` Saturday-only weekend, US `America/New_York` DST, Germany `Europe/Berlin`), and `HolidayCalendar`.
  - `CalendarDays` service contracts include weekends; `BusinessDays` contracts apply effective weekend/holiday rules.
  - Invalid/missing timezone fails closed (`SlaEvaluationStatus.IndeterminateDueToMissingPolicy`, `EstimatedDeliveryDateUtc = null`) while preserving actual dispatch and delivery evidence.
  - Fixed hardcoded `CarrierServiceLevel.StandardGround` in `TransportationProjectionService` (`ProcessShipmentDeliveredAsync` & `ProcessDeliveryExceptionRecordedAsync`) and hardcoded `"CARRIER"` in `DelayAttributionService.GetShipmentDelayAttributionsAsync`.
- **Multi-Currency Freight & FX Provenance (`TransportationIntelligenceService`):**
  - Strictly partitions charges by validated active ISO-4217 `CurrencyMaster` code (`NPR`, `USD`, `EUR`, etc.) — never combines raw denominations and never relabels source currency.
  - Distinguishes `ExpectedFreightCost`, `EstimatedFreightCost`, `ActualRecordedFreightCost`, `ReconciledFreightCost`, explicit `0.00` charges (`ShipmentsWithExplicitZeroCost`), and missing costs (`ShipmentsWithMissingCost`).
  - Optional reporting-currency conversion uses **only** effective-dated `FxRateApprovalStatus.VerifiedApproved` `FxRateRecord` entries via `WorkforceScheduleContextResolver.TryResolveApprovedFxRateAsync`; missing approved FX is explicitly marked `FxUnavailable`.
  - Expected vs actual currency mismatch marks `HasCurrencyMismatch = true`, `VarianceAmount = null`, and `ReconciliationStatus = "CurrencyMismatchUnavailable"`.
  - Read-only analytical reconciliation — never mutates billing invoices or financial ledgers.

---

## 5. Regression, PostgreSQL & Live-Browser Verification

- **Unit Tests (`tests/Warehouse3PL.UnitTests/Analytics/Phase754TransportationAnalyticsTests.cs`):**
  - Multi-country SLA & calendar (`NP` Saturday-only with carrier-wide policy fallback, `US` EDT, `DE` `Europe/Berlin` post-cutoff rollover, `CalendarDays` weekend inclusion).
  - Exact OTDR (`50.0%`), FADR (`66.67%`), unknown SLA exclusion, in-transit exclusion, median transit (`2.00d`), `n < 30` reliability flag, and Client A vs Client B scope isolation.
  - Multi-currency `NPR` + `USD` + `EUR` partitioning, `VerifiedApproved` `USD -> NPR` FX (`135.0`), missing `EUR -> NPR` (`FxUnavailable`), currency mismatch (`VarianceAmount == null`), explicit `0.00` vs missing cost, and tomorrow recalculation rejection.
- **PostgreSQL 16 Verification (`PG-139.1`–`PG-139.5` in `Phase754TransportationAnalyticsPostgresCheck.cs`):**
  - Exact OTDR/FADR & Client isolation over live PostgreSQL HTTP, native currency partitions + `VerifiedApproved` FX (`USD -> NPR = 2700.00`) + `FxUnavailable` (`EUR`), Client `403` on `/freight/summary`, Driver `403`, live DB `TransportationFinancialView` permission revocation taking immediate effect with the same JWT, advisory-locked `POST /recalculate`, and future-date rejection.
- **Live Backend Playwright E2E (`phase754-live-transportation-intelligence.spec.ts`):**
  - Verified all 21 mandatory scenarios end-to-end against live ASP.NET Core + PostgreSQL 16 + Redis 7 + Vite frontend, including Nepal/NPR (`50.0%` OTDR, `NPR 1150.00` + `EUR FxUnavailable`), US/USD (`100.0%` OTDR, `USD 25.00`), Missing-SLA facility (`Not available`), carrier drill-down, `PercentileRangeChartSvg` + `< 30` sample banner, synchronized delayed obsolete-response fencing, transient `500` + Retry recovery, live DB permission revocation, Client/Driver `403` denials, and 4-viewport (`1440×900`, `1024×768`, `768×1024`, `375×812`) zero-overflow verification across all 4 tabs.

---

## 6. Remaining Limitations & Repository Preservation

- **Remaining Limitations:**
  - Legacy Phase 6.4 `FreightCostVarianceService` / `CarrierFreightCostSummary` retains its `*Usd` column/DTO contract for backward compatibility with existing Phase 6.4 tests; multi-country native-currency freight intelligence is served through `/api/v1/analytics/transportation/freight/summary`.
  - Declared goods replacement valuation is not yet captured in the outbound domain model; claims readiness explicitly discloses `"Unavailable — Declared goods valuation not captured"`.
  - Production recurring projection schedulers and external carrier live integrations remain deferred/disabled (D2/D5 gates disabled).
- **Repository Preservation:**
  - `main` and `origin/main` preserved unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`.
  - All user-owned local/untracked artifacts (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) remain untouched.
  - Phase 7.5.5 and Phase 8 have not been started.

---

## 7. Acceptance Gate Status

Phase 7.5.4 — Transportation & Carrier Analytics is implemented, verified 3/3 GREEN in GitHub Actions CI Run #513 (`49118856995`) on `367fcedc2419914dde7b527dc521e7a6491e58c9`, and **stopped at the Phase 7.5.4 Independent Acceptance Gate** awaiting formal review and Phase 7.5.5 authorization.
