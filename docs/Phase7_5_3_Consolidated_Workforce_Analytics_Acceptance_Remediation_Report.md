# Phase 7.5.3 — Consolidated Workforce Analytics Acceptance Remediation Report (`P753-F01`–`P753-F07`)

**Status:** Pending Independent Acceptance Gate (Implementation & CI 3/3 GREEN)  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Starting Baseline:** `da3e005c2ad1229d059e82391c89d519757f4b4` / Docs `263ad074fbc022db3e18c98ea8f059a53e3bae11`  
**CI-Verified Implementation SHA:** `fe01cc31296d445c51ba2c9d11c12d894caec20e` (built atop remediation core commit `c422974a837e7e16bf385a4eb2c1e0fb2951ce61`)  
**Verified GitHub Actions CI:** Workflow **#506**, Run **`49100081290`**, Attempt **1** — **3/3 Jobs Passed**  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged)

---

## 1. Executive Summary

All seven consolidated independent acceptance findings (`P753-F01` through `P753-F07`) for **Phase 7.5.3 — Workforce Analytics** have been remediated together in a single cohesive architectural pass, preserving the integrated Workforce Intelligence UI, reusable analytics UI kit, currency-partitioned labor costing, and accepted Phase 7.5.1A/7.5.1B/7.5.2 security and provenance contracts.

### Verification Evidence Summary

| Suite / Gate | Result | Details |
|---|---|---|
| **GitHub Actions Workflow #506 (Run `49100081290`, Attempt 1)** | **3/3 PASSED** | Executed on `fe01cc31296d445c51ba2c9d11c12d894caec20e` |
| `.NET Unit & Security Regression Tests` (Job `151035950822`) | **PASSED** | **1,695 / 1,695** passed (0 failed, 0 skipped), including 11 `Phase753WorkforceAnalyticsTests` |
| `rollback-retry` PostgreSQL Verification (Job `151035951036`) | **PASSED** | **PG-1 through PG-138.9** passed, including additive nullable migration `20261213101546_Phase753_WorkforceRemediationProvenance`, concurrent `pg_advisory_xact_lock` recalculation (`PG-138.7`), consumed-standard immutability (`PG-138.8`), and legacy `NULL` schedule provenance (`PG-138.9`) |
| `MDM-2.6 Live Backend Playwright E2E` (Job `151035951030`) | **PASSED** | **17 / 17** live browser + PostgreSQL 16 + Redis 7 scenarios passed, including `phase753-live-workforce-intelligence.spec.ts` |
| Frontend `tsc --noEmit` + `vite build` + Vitest | **PASSED** | **0 TypeScript errors**, clean Vite bundle, **22/22 test files (159/159 tests)** passed |

---

## 2. Finding-by-Finding Closure Matrix (`P753-F01`–`P753-F07`)

### `P753-F01` — Authoritative Working-Day & Schedule Semantics

- **Files Modified:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/WorkforceScheduleContextResolver.cs`
  - `src/Core/Warehouse3PL.Application/Common/Models/AnalyticsModels.cs`
  - `src/UI/Nexus3PLFrontend/src/pages/analytics/Workforce/WorkforceOverviewTab.tsx`
- **Root Cause Corrected:**
  1. Missing/invalid facility timezone previously fell back to `UTC` silently; now fails closed via `TryResolveTimeZoneInfo` returning `UnavailableInvalidTimezone` (`HasAuthoritativeSchedule = false`, `IsWorkingDay = null`).
  2. Non-working weekly rest days and facility holidays previously inherited normal facility shift opening hours as an authoritative schedule; now returns `UnavailableWeeklyRestDay` / `UnavailableHolidayNonWorkingDay` with `HasAuthoritativeSchedule = false` while preserving all observed task activity without calculating misleading ordinary utilization.
  3. Missing break configuration (`DefaultScheduledBreakMinutes == null`) previously defaulted to `0m` authoritative break; now fails closed with `UnavailableMissingBreakConfig` (`HasAuthoritativeSchedule = false`) while explicitly preserving `0m` when configured (`DefaultScheduledBreakMinutes == 0m`).
  4. Zone-specific standards could match when `zoneId == null`; now strictly restricted to `p.ZoneId == null` when no zone is supplied.
  5. Added explicit `ScheduleBasis` (`PolicyScheduleEstimate`, `ObservedNonWorkingDayActivity`, `Unavailable`, `LegacyUnknownProvenance`) distinguishing policy-configured schedule estimates from actual worker attendance.
  6. Added deterministic DST local-time conversion (`ConvertLocalWallTimeToUtcDeterministic`) handling both spring-forward nonexistent local times (advancing deterministically to first valid instant after gap) and fall-back ambiguous local times (deterministic standard/daylight offset selection), preserving Nepal `UTC+05:45` (Saturday-only weekend), US DST, overnight shifts, and `Europe/Berlin`.
- **Verification:** `P753_F01_FailClosedInvalidTimezone_NonWorkingHolidayRestDay_MissingBreak_ZeroBreak_ZoneExclusion_AndDst` (unit test) + `PG-138.2` / `PG-138.4`.

---

### `P753-F02` — Historical Workforce Recalculation Integrity

- **Files Modified:**
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/WorkerTaskExecutionLog.cs`
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/DailyWorkerProductivitySummary.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/WorkerTaskExecutionLogConfiguration.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/DailyWorkerProductivitySummaryConfiguration.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261213101546_Phase753_WorkforceRemediationProvenance.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsProjectionService.cs`
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IAnalyticsProjectionService.cs`
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/WorkforceAnalyticsController.cs`
- **Root Cause Corrected:**
  1. Added 8 additive nullable event-time schedule provenance columns on `worker_task_execution_logs` (`event_shift_minutes`, `event_scheduled_break_minutes`, `event_has_authoritative_schedule`, `event_shift_minutes_source`, `event_facility_timezone`, `event_is_working_day`, `event_calendar_status`, `event_is_overnight_shift`) and 4 additive nullable columns on `daily_worker_productivity_summaries` (`evaluation_mode`, `schedule_basis`, `has_authoritative_break_config`, `is_overnight_shift`).
  2. Default recalculation (`allowEstimatedReevaluation: false`) now executes strict **`HistoricalReconstruction`**: it uses persisted event-time schedule provenance from `WorkerTaskExecutionLog` and marks summaries with missing historical provenance as unavailable (`UnavailableHistoricalScheduleProvenance`) rather than silently rewriting history with current mutable master data. Explicit opt-in `allowEstimatedReevaluation: true` records `EvaluationMode = "EstimatedReevaluation"`.
  3. Overnight shifts spanning two UTC dates split onto the single shift denominator (`OvernightContinuationSplit`) rather than double-counting shift capacity across both UTC dates.
  4. Enforced date-range validation (`endDateUtc < startDateUtc` or excessive window rejected) and serialized concurrent recalculations using PostgreSQL transaction-scoped advisory locks (`pg_advisory_xact_lock`).
- **Verification:** `P753_F02_HistoricalReconstruction_PreventsRetroactiveScheduleDrift_AndOvernightSingleDenominator` (unit test), `PG-138.7` (real PostgreSQL concurrent recalculation via two independent contexts), and live E2E recalculation banner assertion (`HistoricalReconstruction`).

---

### `P753-F03` — Authoritative Labor-Cost Allocation

- **Files Modified:**
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/DailyWorkerProductivitySummary.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsQueryService.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/WorkforceScheduleContextResolver.cs`
  - `src/Core/Warehouse3PL.Application/Common/Models/AnalyticsModels.cs`
  - `src/UI/Nexus3PLFrontend/src/pages/analytics/Workforce/LaborCostsStandardsTab.tsx`
- **Root Cause Corrected:**
  1. Replaced facility/department arithmetic-average idle wage imputation with **`WorkerSpecificEventWage`**: each non-break idle interval is priced exclusively using that worker's own temporally nearest authoritative costed task execution log (`HourlyWageRate > 0`, non-null `CurrencyCode`). Idle intervals for workers without an authoritative costed log remain unpriced (`UnpricedIdleMinutes`, `UnpricedIdleIntervalCount`) and never borrow another worker's wage.
  2. Eliminated cross-currency duplicate idle attribution by attributing each priced idle interval only to the native currency partition of its matched worker log.
  3. Hardened `DailyWorkerProductivitySummary.RecordTaskExecution` and `RecalculateMetrics` to fail closed to `MixedCurrencyPartitioned` (clearing `CurrencyCode` and `TotalLaborCost = 0m`) if incompatible currencies hit the same worker-day summary, preventing raw cross-currency addition.
  4. Distinguished actual-wage standard cost vs configured-standard-wage cost (`ConfiguredStandardWageCost`, `StandardWageRateVariance`) and surfaced full FX provenance (`ReportingFxRate`, `ReportingFxEffectiveDateUtc`, `ReportingFxSource`, `ReportingFxProvenance`).
- **Verification:** `P753_F03_WorkerSpecificIdleCost_NoFacilityAverageBorrowing_UnpricedIdle_AndMixedCurrencyFailClosed` (unit test) and live Playwright E2E unequal two-worker test (`selfUser @ NPR 200/hr` + `30m` idle = `NPR 100` idle + `npWorker2User @ NPR 600/hr` + `0m` idle -> exact `NPR 900.00`, not facility-average `NPR 1,000.00`, with `WorkerSpecificEventWage` badge).

---

### `P753-F04` — Legacy Schedule Provenance

- **Files Modified:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsQueryService.cs`
  - `src/Core/Warehouse3PL.Application/Common/Models/AnalyticsModels.cs`
  - `src/UI/Nexus3PLFrontend/src/pages/analytics/Workforce/WorkforceOverviewTab.tsx`
- **Root Cause Corrected:**
  1. Replaced every `HasAuthoritativeSchedule != false` check across the entire codebase (0 remaining occurrences in `src/`) with strict positive `HasAuthoritativeSchedule == true`.
  2. Legacy rows with `HasAuthoritativeSchedule == null` now evaluate as `IsUtilizationAvailable = false` with `ScheduleBasis = "LegacyUnknownProvenance"` instead of being misclassified as authoritative schedules.
  3. Surfaced `ScheduleCoveragePercent` and `UnscheduledSummaryCount` in facility and department workforce summaries and rendered them in `WorkforceOverviewTab.tsx`.
- **Verification:** `P753_F04_LegacyNullScheduleProvenance_FailsClosed_AndSurfacesScheduleCoverage` (unit test), `PG-138.9` (PostgreSQL legacy `NULL` row check), and live Playwright E2E `noSchedFacId` (`has_authoritative_schedule = NULL` -> `Unavailable (No Schedule)`).

---

### `P753-F05` — Workforce Authorization & Monetary Configuration Contract

- **Files Modified:**
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IAnalyticsQueryService.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsQueryService.cs`
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/WorkforceAnalyticsController.cs`
- **Root Cause Corrected:**
  1. Propagated DB-authoritative `AuthorizedAnalyticsScope` into `GetLaborStandardProfilesAsync`, enforcing SQL facility constraints (`authorizedScope.AllowedFacilityIds`) and live DB `WorkforceCostView` permission checks before returning wage fields (`StandardHourlyWageRate`, `CurrencyCode`).
  2. Enforced explicit **Monetary Configuration Authorization Contract** on `POST /api/v1/analytics/workforce/standards` and `PUT /api/v1/analytics/workforce/standards/{id}`: setting or modifying `StandardHourlyWageRate` or `CurrencyCode` requires **both** `analytics:workforce:manage-standards` AND `analytics:workforce:cost-view` (or DB-authoritative `SuperAdmin`), while operational non-monetary standard administration remains permitted for `analytics:workforce:manage-standards`.
- **Verification:** `P753_F05_And_F06_StandardsMonetaryConfigAuth_OverlapRejection_AndNoCurrencyOnlyRedenomination` (unit test), `PG-138.3` (HTTP 403 on unauthorized monetary config), and live Playwright E2E unauthorized wage mutation `403` + live DB `WorkforceCostView` grant→`200`→revoke→`403` mid-session with the same JWT.

---

### `P753-F06` — Effective-Dated Labor-Standard Integrity

- **Files Modified:**
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/WorkforceAnalyticsController.cs`
  - `src/UI/Nexus3PLFrontend/src/pages/analytics/Workforce/LaborCostsStandardsTab.tsx`
- **Root Cause Corrected:**
  1. Enforced consumed-standard immutability on `PUT /api/v1/analytics/workforce/standards/{id}`: once any `WorkerTaskExecutionLog` references `StandardProfileId == id`, in-place material mutation is rejected (HTTP `422`), permitting only safe retirement (`IsActive = false`) or closing `EffectiveToUtc > maxConsumedCompletedAtUtc`.
  2. Enforced half-open `[EffectiveFromUtc, EffectiveToUtc)` non-overlap, version uniqueness, and strict version monotonicity on `POST /api/v1/analytics/workforce/standards` under a PostgreSQL transaction-scoped advisory lock (`workforce_std:{facilityId}:{activityType}`).
  3. Rejected currency-only redenomination (changing `CurrencyCode` without updating `StandardHourlyWageRate` or explicitly re-pricing).
  4. Added `"New Version"` action in `LaborCostsStandardsTab.tsx` so operators create a new effective-dated version rather than mutating consumed historical profiles.
- **Verification:** `P753_F05_And_F06_StandardsMonetaryConfigAuth_OverlapRejection_AndNoCurrencyOnlyRedenomination` (unit test), `PG-138.8` (PostgreSQL consumed-standard `PUT` rejection), and live Playwright E2E consumed-standard `PUT` rejection (`422`).

---

### `P753-F07` — Deterministic Live Browser & PostgreSQL Verification

- **Files Modified:**
  - `src/UI/Nexus3PLFrontend/e2e-live/phase753-live-workforce-intelligence.spec.ts`
  - `tests/verification/Phase73PostgresCheck/Phase753WorkforceAnalyticsPostgresCheck.cs`
  - `tests/Warehouse3PL.UnitTests/Analytics/Phase753WorkforceAnalyticsTests.cs`
- **Verified Deterministic Scenarios:**
  - Multi-country Nepal (`Asia/Kathmandu`, `NPR`, Saturday-only weekend) and US (`America/Chicago`, `USD`) workflows.
  - Unequal two-worker NP idle cost allocation (`selfUser @ NPR 200/hr` + `30m` non-break idle = `NPR 100`, `npWorker2User @ NPR 600/hr` + `0m` idle -> exact `NPR 900.00`, `WorkerSpecificEventWage` pill, `ScheduledBreak` excluded).
  - Legacy `NULL` schedule provenance (`noSchedFacId` with `has_authoritative_schedule = NULL` -> `Unavailable (No Schedule)` + `UnavailableMissingWage`).
  - Consumed-standard `PUT` rejection (`422`), new standard creation via UI, and `HistoricalReconstruction` recalculation banner verification.
  - Synchronized delayed obsolete-response fencing on facility switch, transient `500` error + Retry recovery, and 4-viewport (`1440×900`, `1024×768`, `768×1024`, `375×812`) zero-overflow verification across all 4 tabs.
  - DB-authoritative RBAC: cross-facility worker history isolation, unauthorized monetary standard creation `403`, live DB `WorkforceCostView` grant→`200`→revoke→`403` mid-session with same JWT, Self-View-Only Staff banner/scoping, and Client + Driver `403` denials.

---

## 3. Repository Hygiene & Preserved Boundaries

- **Additive Migration Only:** `20261213101546_Phase753_WorkforceRemediationProvenance` adds 12 nullable columns only; zero destructive schema changes, zero backfilled fabricated provenance.
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`.
- **Preserved User-Owned Artifacts:** `Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `src/Presentation/Warehouse3PL.WebApi/Controllers/ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, and `mapnav/` remain completely untouched.
- **Out-of-Scope Phases Not Started:** Phase 7.5.4 and Phase 8 have not been started. External production gates remain disabled.

---

## 4. Acceptance Gate Status

All seven consolidated findings (`P753-F01`–`P753-F07`) are implemented, regression-tested, and verified 3/3 GREEN in GitHub Actions CI Run #506 (`49100081290`). Execution is **stopped at the Phase 7.5.3 Independent Acceptance Gate** awaiting formal closure review.
