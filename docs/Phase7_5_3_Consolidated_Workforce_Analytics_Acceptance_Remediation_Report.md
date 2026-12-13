# Phase 7.5.3 — Consolidated Workforce Analytics Acceptance Remediation Report (`P753-F01`–`P753-F07`)

**Status:** **FORMALLY ACCEPTED AND CLOSED** (Independent Acceptance Verified)  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Starting Baseline:** `da3e005c2ad1229d059e82391c89d519757f4b4` / Docs `263ad074fbc022db3e18c98ea8f059a53e3bae11`  
**Prior Consolidated CI-Verified SHA:** `fe01cc31296d445c51ba2c9d11c12d894caec20e` (Workflow #506, Run `49100081290`, 3/3 passed)  
**Final Residual CI-Verified Implementation SHA:** `edbcb9bb11a48330cc2c2bcaf814cc5ea8b28f41` (built atop residual core commit `de20880295b1ded3e66e3a044d6df01864d70b78`)  
**Verified Final Residual GitHub Actions CI:** Workflow **#509**, Run **`49107193090`**, Attempt **1** — **3/3 Jobs Passed**  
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

## 4. Final Residual Acceptance Closure (`P753-F02-R01` & `P753-F03-R01`)

Following independent review of `fe01cc31296d445c51ba2c9d11c12d894caec20e`, two targeted residual findings (`P753-F02-R01` and `P753-F03-R01`) plus residual browser/PostgreSQL verification were completed without reopening accepted findings.

### 4.1 `P753-F02-R01` — Date-Range-Independent Overnight & UTC-Crossing Shift Reconstruction

- **Deterministic Shift Identity & Denominator Ownership Contract:**
  - Canonical shift identity is `(FacilityId, WorkerUserId, FacilityLocalDate)` using persisted event-time `FacilityLocalDate` on `WorkerTaskExecutionLog`.
  - The single canonical denominator owner for any shift spanning two UTC dates (both local-overnight shifts and non-UTC shifts crossing UTC midnight, e.g., `America/New_York` `15:00–23:00` EDT spanning `19:00Z` Day 1 to `03:00Z` Day 2) is the **earliest persisted UTC snapshot date** (`MIN(CompletedAtUtc.Date)`) across **all** persisted `WorkerTaskExecutionLogs` in the database for `(FacilityId, WorkerUserId, FacilityLocalDate)` — completely independent of the requested recalculation window or execution order.
  - Any later UTC snapshot date for that shift is deterministically marked `OvernightContinuationSplit` (`HasAuthoritativeSchedule = false`, `TotalShiftMinutes = 0m`, `ScheduledBreakMinutes = 0m`), and any stale later out-of-range summary that previously held a denominator (e.g., from out-of-order ingestion) is demoted via `DailyWorkerProductivitySummary.MarkAsOvernightContinuationSplit(...)` in the same transaction.
  - Missing overnight shift identity (`EventIsOvernightShift == true && string.IsNullOrWhiteSpace(FacilityLocalDate)`) fails closed to `UnavailableOvernightShiftProvenance` (`0m` shift denominator, never guessed).
  - Consistent canonical semantics are applied identically in both original event projection (`GetOrCreateWorkerSummaryAsync`) and historical recalculation (`RecalculateFacilityWorkforceSummariesAsync`).
  - **Compatible Utilization Aggregation (`ComputeCompatibleUtilization`):** Aggregated facility, department, and worker roster utilization queries (`AnalyticsQueryService`) sum productive minutes from both authoritative scheduled rows and matching `OvernightContinuationSplit` rows whose owning `(WorkerUserId, FacilityLocalDate)` is present in the same query window, while counting the shift denominator strictly once. Querying a continuation date alone preserves productive hours intact with `IsUtilizationAvailable = false`.
  - **Future-Date Validation:** Tightened `RecalculateFacilityWorkforceSummariesAsync` from `endDay > DateTime.UtcNow.Date.AddDays(1)` to `endDay > DateTime.UtcNow.Date`, rejecting tomorrow and all future UTC dates with `ValidationException`.
- **Cross-Date Reconstruction & Concurrency Evidence:**
  - **Unit Test:** `P753_F02_R01_OvernightShift_DateRangeIndependent_ReverseOrder_MissingProvenance_AndTomorrowRejection` (`Phase753WorkforceAnalyticsTests.cs`) verifies recalculating both dates together, Day 2 alone, Day 1 alone, reverse order (Day 2 then Day 1), aggregated utilization `120 / 450 = 26.67%`, Day 2 alone `IsUtilizationAvailable = false` with `1.0h` productive intact, missing shift identity fail-closed, and tomorrow rejection.
  - **Real PostgreSQL 16 (`PG-138.10`):** Verifies cross-UTC-date shift (`America/New_York` `15:00–23:00` EDT across `2026-06-08T22:00Z` and `2026-06-09T01:30Z`) under `[Day 1, Day 2]`, `[Day 2]` alone, `[Day 1]` alone, reverse order, **concurrent overlapping recalculations** (`Task.WhenAll` across `[Day 1, Day 2]` and `[Day 2, Day 2]` via independent scopes under `pg_advisory_xact_lock`), and tomorrow rejection.

### 4.2 `P753-F03-R01` — Authoritative vs Explicitly Separated Estimated Idle Wage Evidence

- **Additive Nullable Schema Provenance (`20261213113315_Phase753_IdleIntervalWageProvenance`):**
  - Added 3 nullable columns to `worker_idle_interval_records`: `hourly_wage_rate`, `currency_code`, `wage_provenance_status` (verified in `PG-138.1` — 35 additive nullable columns total; zero historical backfills).
- **Authoritative vs Estimated Idle-Cost Contract (`AnalyticsQueryService.GetLaborCostAnalysisAsync`):**
  1. **Authoritative Idle Cost (`AuthoritativeIntervalWage`):** Computed strictly from immutable interval-time wage evidence on `WorkerIdleIntervalRecord` (`HourlyWageRate > 0` and active ISO-4217 `CurrencyCode` in `CurrencyMaster`). Only authoritative direct cost + authoritative idle cost enter `AuthoritativeTotalLaborCost`, `TotalLaborCost`, `IdleTimeCost`, and FX-converted `ConvertedTotalLaborCost`.
  2. **Explicit Estimated Idle Cost (`EstimatedWorkerNearestTask12h`):** When an idle interval lacks immutable interval-time wage evidence, it may be estimated **only** from that same worker's own authoritative costed task logs within a documented **`±12 hour`** applicability window (`IdleCostEstimationContract = "AuthoritativeIntervalWagePreferred;FallbackEstimatedWorkerNearestTaskWithin12h;BoundarySpanningAndEqualDistanceConflictsExcluded"`), and reported strictly in separate `EstimatedIdleTimeCost` / `EstimatedTotalLaborCost` fields — **never** merged into authoritative totals.
  3. **Strict Ambiguity & Boundary Exclusion:**
     - Intervals spanning an effective wage rate or currency change between immediate bounding/overlapping task logs without immutable interval-time evidence are marked **Ambiguous / Excluded** (`AmbiguousIdleMinutes`, `AmbiguousIdleIntervalCount`, `UnpricedIdleMinutes`).
     - Equal-distance ties with conflicting wage rates (even in the same currency) or conflicting currencies are marked **Ambiguous / Excluded** with zero duplicate cross-currency attribution.
     - Unrelated historical or future task logs beyond `±12 hours` are excluded (`UnpricedIdleMinutes`).
     - `ScheduledBreak` intervals remain excluded from both authoritative and estimated idle costs.
     - Another worker's wage rate is never borrowed.
- **Frontend Presentation (`LaborCostsStandardsTab.tsx` & `workforceIntelligenceApi.ts`):**
  - Displays dynamic `IdleCostAllocationMethod` (`AuthoritativeIntervalWage`, `EstimatedWorkerNearestTask12h`, `MixedAuthoritativeAndEstimated`, `Unavailable`, `NoNonBreakIdle`).
  - Separates `Non-Break Idle Cost (Authoritative)` KPI from `Estimated Idle (Separate)` / `Est. Total` subtitle and separate `Auth. Idle`, `Est. Idle (Sep.)`, and `Auth. Total` columns in the Currency-Partitioned Labor Cost Ledger, plus explicit `Estimated Idle (Separate)` and `Ambiguous Idle Excluded` context pills.
- **Exact Monetary & Browser Regression Evidence:**
  - **Unit Test:** `P753_F03_R01_AuthoritativeVsEstimatedIdle_WageAndCurrencyChanges_EqualDistanceConflicts_BoundarySpanning` verifies authoritative interval wage (`NPR 120`), scheduled-break exclusion (`30m`), wage-change boundary spanning (`Ambiguous`), equal-distance same-currency & cross-currency conflicts (`Ambiguous`, zero cross-currency duplication), `>12h` unpriced exclusion, and bounded `±12h` worker-specific estimate (`NPR 100`, strictly separate from authoritative `NPR 1,520`).
  - **Real PostgreSQL 16 (`PG-138.11`):** Verifies `MixedAuthoritativeAndEstimated` over PostgreSQL HTTP (`authoritativeDirect = 50.00`, `authoritativeIdle = 15.00`, `authoritativeTotal = 65.00`, `estimatedIdle = 12.50`, `estimatedTotal = 77.50`).
  - **Live Playwright E2E (`phase753-live-workforce-intelligence.spec.ts`):** Preserves the two-worker Nepal fixture (`selfUser @ NPR 200/hr` + `30m` idle, `npWorker2User @ NPR 600/hr` + `0m` idle) and verifies in the live browser: `kpi-total-labor-cost = NPR 800.00` (Authoritative), `kpi-idle-labor-cost = NPR 0.00` + `Estimated Idle (Separate): NPR 100.00 | Est. Total: NPR 900.00`, `cost-idle-method-pill = EstimatedWorkerNearestTask12h`, and `cost-estimated-idle-pill = 30.0 min`, alongside all preserved RBAC, revocation, immutability, multi-country, and 4-viewport assertions.

### 4.3 Final Residual Verification Summary (Workflow #509, Run `49107193090`, Attempt 1)

| Suite / Gate | Result | Details |
|---|---|---|
| `.NET Unit & Security Regression Tests` (Job `151058408304`) | **PASSED** | **1,697 / 1,697** passed (0 failed, 0 skipped), including 13 `Phase753WorkforceAnalyticsTests` |
| `rollback-retry` PostgreSQL Verification (Job `151058408066`) | **PASSED** | **PG-1 through PG-138.11** passed (including `PG-138.1` 35 columns, `PG-138.10`, `PG-138.11`) |
| `MDM-2.6 Live Backend Playwright E2E` (Job `151058408339`) | **PASSED** | **17 / 17** passed |
| Frontend `tsc --noEmit` + `vite build` + Vitest | **PASSED** | **0 errors**, **22/22 test files (159/159 tests)** passed |

### 4.4 Remaining Known Limitations

- `facility_calendars` retains its existing MDM-1.2 PostgreSQL check constraint `ck_facility_calendars_hours` (`workday_end_local_time > workday_start_local_time`); cross-UTC-date shifts driven by timezone offset (e.g. `America/New_York` evening shifts) are natively persisted via `FacilityCalendar`, while local-midnight-crossing overnight schedules rely on `LaborStandardProfile` / event-time provenance unless a future calendar schema enhancement relaxes `ck_facility_calendars_hours`.
- Idle intervals recorded without immutable interval-time wage evidence remain explicitly classified as bounded estimates (`±12h`) or unavailable/ambiguous rather than authoritative payroll records.

---

## 5. Formal Acceptance & Closure

**Phase 7.5.3 — Workforce Analytics is FORMALLY ACCEPTED AND CLOSED.**

All consolidated findings (`P753-F01`–`P753-F07`) and targeted final residual findings (`P753-F02-R01` and `P753-F03-R01`) have passed independent acceptance review on CI-verified implementation SHA `edbcb9bb11a48330cc2c2bcaf814cc5ea8b28f41` (GitHub Actions Workflow #509, Run `49107193090`, Attempt 1, 3/3 jobs passed: 1,697/1,697 .NET tests, PG-1 through PG-138.11, 159/159 Vitest, 17/17 Live Backend Playwright E2E).

All accepted schedule, workforce privacy, historical reconstruction, labor-standard versioning, and monetary provenance contracts (including strict separation of estimated workforce idle costs from authoritative monetary evidence) are preserved as the accepted baseline for Phase 7.5.4.
