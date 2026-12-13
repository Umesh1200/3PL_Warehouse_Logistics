# Phase 7.5.3 — Workforce Analytics Implementation & Verification Report

**Status:** Implemented, verified across `.NET` (`1,690/1,690`), PostgreSQL 16 (`PG-1–PG-138.6`), Vitest (`159/159`), frontend production build, and live-backend Playwright E2E (`17/17` including all 20 mandatory Workforce Intelligence scenarios across 4 responsive viewports), and ready for the **Phase 7.5.3 Independent Acceptance Gate**.

---

## 1. Starting Accepted Baseline & Repository Evidence

| Item | Verified Value |
|---|---|
| **Repository** | `Umesh1200/3PL_Warehouse_Logistics` |
| **Feature Branch** | `feature/phase-7-enterprise-frontend` |
| **Starting Accepted Phase 7.5.2 Implementation SHA** | `17e9b3a481b0e8e501d62e1a26d06128cee43538` |
| **Starting Accepted Phase 7.5.2 Documentation HEAD** | `c28ec83db19c0519bb1a00f39d3cf7652f39b06e` |
| **Phase 7.5.2 Formal Closure Recorded** | `docs/Phase7_5_2_Consolidated_Space_Slotting_And_Affinity_Acceptance_Remediation_Report.md` (Section 6) |
| **CI-Verified Phase 7.5.3 Implementation SHA** | `da3e005c2ad1229d059e823910c77844433b8fea` |
| **Additive Migration** | `20261213080018_Phase753_WorkforceShiftAndCurrencyProvenance.cs` (20 purely additive nullable columns, zero data mutation/backfill) |
| **Preserved `main` & `origin/main`** | `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged) |
| **GitHub Actions CI** | **Workflow #503**, **Run `49094259670`**, **Attempt 1** — **3 / 3 jobs passed (`success`)** |

---

## 2. Integrated Routes, Navigation & Frontend Architecture

- **Frontend Application:** `src/UI/Nexus3PLFrontend` (zero Tailwind, zero charting libraries, zero separate frontend apps).
- **Route:** `/app/analytics/workforce` (wired in `src/App.tsx` under `INTELLIGENCE & OVERSIGHT / WORKFORCE INTELLIGENCE`).
- **Sidebar Navigation:** Added `Workforce Intelligence` under **Intelligence & Oversight** in `src/components/layout/Sidebar.tsx`, restricted to `UserType.Staff` holding any of `analytics:workforce:view`, `analytics:workforce:self-view`, `analytics:workforce:cost-view`, or `analytics:workforce:manage-standards`.
- **Reused Phase 7.5.1B/7.5.2 Shared Components:** `AppShell`, `AuthContext`, `FacilityContext`, `PermissionGuard`, `apiClient`, `AnalyticsKpiCard`, `FreshnessBadge`, `HorizontalBarChart`, `AnalyticsMethodologyNotice`, `AnalyticsLoadingState`, `AnalyticsEmptyState`, `AnalyticsErrorState`, and `src/styles/analytics.css`.
- **New Frontend Components & Modules:**
  - `src/services/workforceIntelligenceApi.ts` — typed API client with `AbortSignal` support for all workforce endpoints.
  - `src/components/analytics/WorkforceTrendSvg.tsx` — lightweight accessible SVG trend visualization (Efficiency % & Utilization %) with Chart/Table Equivalent toggle.
  - `src/components/analytics/WorkforceTimeBreakdownSvg.tsx` — lightweight accessible SVG stacked bar separating Productive Time, Authorized Break, Non-Break Idle, Unobserved/Missing Time, and Overtime (with explicit unavailable-schedule state).
  - `src/pages/analytics/WorkforceIntelligencePage.tsx` — principal gating (Driver/Client 403 banners with zero API calls), permission-aware tab list (distinct Manager, Cost Analyst, and Self-View-Only Staff experiences), and `scopeKey`-based remounting/reset on facility/date/window switches.
  - `src/pages/analytics/Workforce/WorkforceOverviewTab.tsx` — Tab 1: Overview KPIs, freshness/calendar/schedule pills, authorized Recalculation button, evidence-backed operational bottlenecks, departmental comparison bar chart & table, and historical trend.
  - `src/pages/analytics/Workforce/WorkerProductivityTasksTab.tsx` — Tab 2: Authorized facility worker roster (hidden & unqueried for Self-View-Only Staff), worker productivity drill-down, and task execution history with actual-vs-standard variance & event-time standard provenance.
  - `src/pages/analytics/Workforce/UtilizationIdleAnalysisTab.tsx` — Tab 3: Department utilization comparison, worker time breakdown (`WorkforceTimeBreakdownSvg`), shift/calendar provenance, missing-schedule notice, and idle/break interval inspection.
  - `src/pages/analytics/Workforce/LaborCostsStandardsTab.tsx` — Tab 4: Strictly `WorkforceCostView`-gated labor cost intelligence (never queried when unauthorized), currency-partitioned ledger, valuation coverage/missing-wage indicators, and authorized Engineered Labor Standards CRUD (`POST` / `PUT` / active toggle).

---

## 3. Complete API Integration Matrix (`WorkforceAnalyticsController`)

| HTTP & Route | Required Permission(s) | Allowed Principals | Scope & Isolation | Purpose |
|---|---|---|---|---|
| `GET /api/v1/analytics/workforce/facility/{facilityId}` | `WorkforceView` | Staff only | Facility-scoped (DB-authoritative) | Facility workforce summary, department breakdowns, schedule/calendar provenance, bottlenecks, currency-partitioned cost summary (cost-gated) |
| `GET /api/v1/analytics/workforce/facility/{facilityId}/workers` | `WorkforceView` | Staff only | Facility-scoped SQL filter | Authorized facility worker roster & period metrics (cost-gated) |
| `GET /api/v1/analytics/workforce/facility/{facilityId}/trends` | `WorkforceView` | Staff only | Facility-scoped SQL filter | Historical daily efficiency, utilization, idle, calendar & cost trends (cost-gated) |
| `GET /api/v1/analytics/workforce/worker/{workerUserId}` | `WorkforceView` OR `WorkforceSelfView` | Staff only | Self-only when `WorkforceSelfView`-only; SQL-filtered by authorized facilities | Daily worker productivity summaries with schedule/calendar/wage provenance (cost-gated) |
| `GET /api/v1/analytics/workforce/worker/{workerUserId}/task-logs` | `WorkforceView` OR `WorkforceSelfView` | Staff only | Self-only or authorized facilities SQL filter | Task execution history, actual-vs-standard variance, event-time standard profile version (cost-gated) |
| `GET /api/v1/analytics/workforce/worker/{workerUserId}/idle-intervals` | `WorkforceView` OR `WorkforceSelfView` | Staff only | Self-only or authorized facilities SQL filter | Idle and break interval inspection (`ScheduledBreak` vs operational idle reasons) |
| `GET /api/v1/analytics/workforce/standards` | `WorkforceView` OR `WorkforceManageStandards` | Staff only | Facility/Global scope + `ValidateZoneOwnershipAsync` | List active (and optionally inactive via `includeInactive=true`) engineered labor standards |
| `POST /api/v1/analytics/workforce/standards` | `WorkforceManageStandards` | Staff only | Facility/Global mutation auth + `ValidateZoneOwnershipAsync` + fail-closed `CurrencyMaster` check | Create effective-dated labor standard with optional shift/break and standard wage |
| `PUT /api/v1/analytics/workforce/standards/{standardId}` | `WorkforceManageStandards` | Staff only | Authorizes BOTH existing and target facility/zone + fail-closed `CurrencyMaster` check | Update/version or activate/deactivate standard without mutating historical task logs |
| `GET /api/v1/analytics/workforce/facility/{facilityId}/cost-analysis` | `WorkforceCostView` | Staff only | Facility-scoped (DB-authoritative) | Currency-partitioned labor costs, excluded breaks, valuation coverage, standard-vs-actual cost variance, `VerifiedApproved` FX conversion |
| `POST /api/v1/analytics/workforce/facility/{facilityId}/recalculate` | `WorkforceManageStandards` | Staff only | Facility-scoped mutation auth + PostgreSQL `pg_advisory_xact_lock` | Authorized recalculation of daily summaries from persisted task & idle logs |

---

## 4. Workforce Calculation Methodologies & Dynamic Shift/Calendar Configuration

- **Efficiency %:** `(StandardLaborHours / ActualLaborHours) * 100`, with high-water-mark overlap clipping on concurrent task durations.
- **Unconflated Throughput Rates:** `UnitsPerHour`, `LinesPerHour`, `CartonsPerHour`, `TasksPerHour` computed independently from `ActualLaborHours`.
- **Dynamic Shift, Break, Timezone & Working Calendar (`WorkforceScheduleContextResolver.cs`):**
  - Eliminated hardcoded `480`-minute shift and `30`-minute break fallbacks in projection and query paths.
  - Precedence: (1) Active effective-dated `LaborStandardProfile.DefaultShiftMinutes` / `DefaultScheduledBreakMinutes` → (2) Active effective-dated `FacilityCalendar` workday boundaries (`WorkdayStartLocalTime`..`WorkdayEndLocalTime`) → (3) Fail-closed `HasAuthoritativeSchedule = false`, `ShiftMinutesSource = "UnavailableSchedule"`, `IsUtilizationAvailable = false` (preserving all valid task & throughput metrics).
  - Multi-country support with zero hardcoded country branches: evaluates `Facility.Timezone` (including Nepal `Asia/Kathmandu` UTC+05:45, US `America/New_York` / `America/Chicago` DST transitions, and third countries such as `DE` / `Europe/Berlin`), `FacilityCalendar.WeeklyRestDaysCsv` (Nepal Saturday-only weekend vs US/DE Saturday+Sunday), `HolidayCalendar`, and overnight shift boundaries (`WorkdayEndLocalTime < WorkdayStartLocalTime` with `ComputeDstAwareShiftMinutes` yielding 420m on spring-forward and 540m on fall-back).
  - Canonical `DateUtc` snapshot key is preserved alongside explicit `FacilityLocalDate` and `FacilityTimezone` columns.
  - `UnobservedMinutes` and `OvertimeMinutes` are separated cleanly from recorded `IdleMinutes` and `ObservedBreakMinutes` — missing tracking evidence is never classified as idle waste.

---

## 5. Effective-Dated Labor Standards & Wage/Currency Provenance

- **Effective-Dated Standards:** `ProcessWorkerTaskExecutionAsyncCore` filters active `LaborStandardProfiles` by `EffectiveFromUtc <= completedUtc && (EffectiveToUtc == null || EffectiveToUtc >= completedUtc)`, binding event-time `StandardProfileId`, `StandardProfileVersion`, and `StandardEvaluationSource` (`ConfiguredLaborStandard` vs `FallbackUnconfiguredStandard`). Updating or deactivating a standard via `PUT /standards/{id}` never mutates historical `WorkerTaskExecutionLog` provenance.
- **Wage & Currency Provenance:**
  - Completely removed the hardcoded `20.0m` fallback wage in `AnalyticsQueryService.GetLaborCostAnalysisAsync`.
  - Excluded `LaborIdleTimeReason.ScheduledBreak` from `IdleTimeCost` and exposed `ExcludedScheduledBreakMinutes`.
  - Event-time `CurrencyCode` is validated fail-closed against active `CurrencyMaster` (`currencies` table) — never inferred from mutable facility or worker configuration.
  - Legacy records with `HourlyWageRate > 0 && CurrencyCode == null` are explicitly classified as `UnavailableUnknownLegacyCurrency` (never backfilled or relabeled).
  - Missing wages (`HourlyWageRate <= 0`) are classified as `UnavailableMissingWage` with `AuthoritativeTotalLaborCost = null` and `ValuationCoveragePercent` reported transparently.
  - Mixed currencies in the same period are partitioned strictly by `CurrencyCode` (`IsMixedCurrency = true`, `ValuationStatus = "MixedCurrencyPartitioned"`) and converted to the facility reporting currency ONLY when `FxRateApprovalStatus.VerifiedApproved` effective-dated FX rates exist.

---

## 6. Workforce Privacy & Independent Permission Matrix

| Permission / Principal | Overview & Roster | Own Productivity / Tasks / Idle | Other Workers | Wage / Cost Fields & `/cost-analysis` | Manage Standards & Recalculate |
|---|---|---|---|---|---|
| `Driver` | 403 Denied (UI + API) | 403 Denied | 403 Denied | 403 Denied | 403 Denied |
| `Client` | 403 Denied (UI + API) | 403 Denied | 403 Denied | 403 Denied | 403 Denied |
| Staff (`WorkforceSelfView` only) | Hidden & 403 | Allowed (own records only, even without `facilities:view`) | 403 Denied (no worker selector in UI) | `null` redacted & 403 (zero UI fetch) | Hidden & 403 |
| Staff (`WorkforceView` only) | Allowed (assigned facility) | Allowed (assigned facility) | Allowed (SQL-filtered to assigned facility only) | `null` redacted & 403 (zero UI fetch) | Read-only standards; 403 on POST/PUT/recalc |
| Staff (`WorkforceView` + `WorkforceCostView`) | Allowed (with currency-partitioned costs) | Allowed | Allowed (facility-scoped) | Allowed (facility-scoped) | 403 unless `WorkforceManageStandards` held |
| Staff (`WorkforceManageStandards`) | — | — | — | Restricted unless `WorkforceCostView` held | Allowed within validated facility/zone scope |

---

## 7. Local & GitHub Actions CI Verification Evidence

### GitHub Actions CI — Workflow #503 (`Run 49094259670`, Attempt 1, SHA `da3e005c2ad1229d059e823910c77844433b8fea`)

| Job | Job ID | Conclusion | Verification Summary |
|---|---|---|---|
| `.NET Unit & Security Regression Tests` | `151017506025` | **`success`** | **1,690 / 1,690 passed** (+6 new exact-value multi-country NP/US/DE, DST/overnight, missing schedule/wage, currency partition + FX, effective-dated standards, and cross-facility privacy regressions in `Phase753WorkforceAnalyticsTests.cs`) |
| `rollback-retry` (PostgreSQL 16 + Redis 7) | `151017506026` | **`success`** | **PG-1 through PG-138.6 passed**, including migration rollback-retry, 20 additive nullable columns (`PG-138.1`), Nepal/US HTTP verification (`PG-138.2`), fail-closed `CurrencyMaster` & zone ownership (`PG-138.3`), monetary confidentiality & zero `$20` fallback (`PG-138.4`), cross-facility worker history & Driver/Client 403 (`PG-138.5`), and advisory-locked recalculation (`PG-138.6`) |
| `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` | `151017505767` | **`success`** | **17 / 17 passed**, including all 20 mandatory Phase 7.5.3 live-browser scenarios (`phase753-live-workforce-intelligence.spec.ts`) and 4-viewport responsive checks (`1440×900`, `1024×768`, `768×1024`, `375×812`, overflow `<= 4px`) across all 4 tabs |
| **Local Frontend Build & Vitest** | — | **`success`** | `tsc --noEmit && vite build`: 0 errors; Vitest: **159 / 159 passed** (`22 / 22` files, +5 new specs in `workforce-intelligence.test.tsx`) |

---

## 8. Changed Files & Additive Migration Summary

- **Domain & Application:** `DailyWorkerProductivitySummary.cs`, `WorkerTaskExecutionLog.cs`, `LaborStandardProfile.cs`, `FacilityCalendar.cs` (opt-in `allowOvernight = false`), `AnalyticsModels.cs`, `IAnalyticsQueryService.cs`, `IAnalyticsProjectionService.cs`.
- **Infrastructure & Persistence:** `WorkforceScheduleContextResolver.cs`, `AnalyticsProjectionService.cs`, `AnalyticsProjectionService.Ingestion.g.cs`, `AnalyticsQueryService.cs`, EF Core configurations (`DailyWorkerProductivitySummaryConfiguration.cs`, `WorkerTaskExecutionLogConfiguration.cs`, `LaborStandardProfileConfiguration.cs`), `ApplicationDbContextModelSnapshot.cs`, and additive migration `20261213080018_Phase753_WorkforceShiftAndCurrencyProvenance.cs`.
- **WebApi:** `WorkforceAnalyticsController.cs`.
- **Frontend (`src/UI/Nexus3PLFrontend`):** `App.tsx`, `Sidebar.tsx`, `components/analytics/index.ts`, `WorkforceTrendSvg.tsx`, `WorkforceTimeBreakdownSvg.tsx`, `services/workforceIntelligenceApi.ts`, `pages/analytics/WorkforceIntelligencePage.tsx`, `pages/analytics/Workforce/*Tab.tsx`.
- **Tests:** `Phase753WorkforceAnalyticsTests.cs`, `WorkforceProductivityAnalyticsTests.cs`, `Phase751ARemediationSecurityTests.cs`, `Phase753WorkforceAnalyticsPostgresCheck.cs`, `Program.cs`, `workforce-intelligence.test.tsx`, `phase753-live-workforce-intelligence.spec.ts`.
- **Documentation:** `docs/Phase7_5_2_Consolidated_Space_Slotting_And_Affinity_Acceptance_Remediation_Report.md` (formal closure), `docs/Phase7_5_3_Workforce_Analytics_Report.md`.

---

## 9. Remaining Limitations & Repository Preservation

- **Remaining Limitations:**
  - Production background scheduler activation remains deferred to Phase 8; recalculation is triggered on demand by authorized `WorkforceManageStandards` callers.
  - Legacy pre-migration workforce records without `CurrencyCode` or `HasAuthoritativeSchedule` remain explicitly marked as unknown/legacy provenance rather than being speculatively backfilled.
  - Real external D2/D5 production integration gates remain disabled.
- **Repository Preservation:**
  - `main` and `origin/main` remain untouched at `a198f02090194ce4d59dec2941c89d519757f4b4`.
  - User-owned local and untracked artifacts (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) remain untouched.
  - **Phase 7.5.4 and Phase 8 have not been started.**

Stopping here at the **Phase 7.5.3 Independent Acceptance Gate**.
