# Phase 7.5.6 — Consolidated Monitoring & Alerts Acceptance Remediation Report (`P756-F01`–`P756-F07`)

## 1. Remediation Baseline & Verified CI Results

- **Repository:** `Umesh1200/3PL_Warehouse_Logistics`
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Starting Phase 7.5.6 Baseline:** Implementation `ab34482e5c08d5d20d4fd531c06593d2e5aa1da0` / Documentation `58b7dc5b15b9c8e2ca39c8e8931b161c436d85f8` (CI Workflow `#538`)
- **CI-Verified Remediated Implementation SHA:** `36474a921233a224794ef7b5cb27f8e6602f3a18` (preceded by `09ae9f69c2e6dc87be562310fc3243ba451084e1`)
- **GitHub Actions CI Workflow `#541`:** Run `49502166389`, Attempt `1` — **3 / 3 PASSED**
  - `.NET Unit & Security Regression Tests` (Job `152395101193`): **PASSED** (**1,720 / 1,720**, `0` failed, `0` skipped)
  - `rollback-retry` (Job `152395101057`): **PASSED** (**PG-1 through PG-141.8** on PostgreSQL 16 + Redis 7)
  - `MDM-2.6 Live Backend Playwright E2E` (Job `152395100674`): **PASSED** (**20 / 20** live scenarios)
- **Frontend Local Verification:** `tsc --noEmit` clean, Vitest **25 / 25 files (174 / 174 tests)** passed, `vite build` clean.
- **Additive EF Core Migration:** `20261215082556_Phase756_ImmutableAlertHistoryAndStableIdentity`
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged).
- **Preserved User-Owned Artifacts Untouched:** `ProfitabilityIntelligenceController.cs`, `Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`.

---

## 2. Finding-by-Finding Remediation Matrix (`P756-F01`–`P756-F07`)

| Finding | Root Cause & Exact Correction | Verification Evidence |
| --- | --- | --- |
| **P756-F01 — Workforce Monitoring Calculation Parity** | Replaced raw `ProductiveWorkMinutes / TotalShiftMinutes` in `MonitoringService.cs` with `ComputeCompatibleWorkforceUtilization` matching `AnalyticsQueryService.ComputeCompatibleUtilization` bit-for-bit: excludes `Math.Max(ScheduledBreakMinutes, ObservedBreakMinutes ?? 0m)` from the shift denominator, preserves explicit `0`-minute breaks, requires `HasAuthoritativeSchedule == true`, groups by `FacilityLocalDate` so `OvernightContinuationSplit` productive minutes pair strictly with their owning `(WorkerUserId, FacilityLocalDate)` denominator, labels partial worker coverage (`PartialFacilityCoverage`) vs complete facility aggregates (`AuthoritativeFacilityAggregate`), marks `ObservationScope = "FacilityWide"`, and preserves worker privacy (no worker names/wages). | `P756_F01_WorkforceCalculationParity_ExcludesBreaks_PreservesZeroBreak_OvernightContinuation_AndPartialCoverage`: 480m shift − 30m break = 450m denom, 360m work -> **80.00%** (threshold 78% -> 0 breaches); 0m break + 60m overnight continuation -> **75.00%** (1 breach, `PartialFacilityCoverage`, `FacilityWide`, `PartiallyEvaluatedAlertsActive`). |
| **P756-F02 — Authoritative Financial Monitoring Evidence** | (1) **Profitability:** Canonical `DailyClientProfitabilityPartitions` alerts are explicitly labeled `EvidenceAvailabilityStatus = "PartialContribution"` (never `"Authoritative"`), exclude rows with `UnresolvedTaxCreditNotesCount > 0` or missing/incomplete revenue/cost evidence, and explicitly disclose exclusion of overhead/unallocated pools/estimated costs. (2) **Freight Variance:** Evaluates shipment-matched `CarrierCostRecords` (`Estimated` quote vs `Reconciled`/`ActualConfirmed` actual strictly in the same active native currency -> `AuthoritativeMatchedFreight`), rejects unmatched cohorts, zero-quote denominators, and unknown/inactive currencies, and restricts `CarrierFreightCostSummaries` fallback to matched quoted/billed shipment counts in active `CurrencyMaster` currencies (`ProjectedSummaryVariance`). (3) **Currency & FX:** Revalidates active source and threshold `CurrencyMaster` at evaluation time (fail-closed); applies `FxRateApprovalStatus.VerifiedApproved` FX strictly with `EffectiveFromUtc <= valuationDateUtc && PublishedAtUtc <= valuationDateUtc` (rejecting next-day FX rates) and preserves target `MinorUnits` precision + full FX provenance. | `P756_AuthoritativeSources_UnknownSla_UnscheduledWorkforce_PartialProfitability_AndVerifiedFx`, `P756_F02_F03_F04_F05_F06_ImmutableOccurrences_NextDayFxRejected_PerRuleFreshness_RevokedAccess_AndStableKeys`, `PG-141.1`. |
| **P756-F03 — Immutable Alert Occurrence & Lifecycle History** | Added additive table `monitoring_alert_transitions` (`MonitoringAlertTransition`), `OccurrenceNumber` & `IsActiveOccurrence` on `MonitoringAlert`, and replaced the full unique index with a PostgreSQL partial unique index `ix_monitoring_alerts_active_occurrence (rule_id, evidence_key) WHERE is_active_occurrence = true` + unique `(rule_id, evidence_key, occurrence_number)`. Recurrence after `Resolved`/`Dismissed` now creates a brand-new immutable occurrence (`OccurrenceNumber + 1`) without overwriting prior `v1` snapshots or ack/resolve/dismiss history. Rule edits while an alert is active close the superseded occurrence (`RuleVersionSuperseded`) and open a consistent `v2` occurrence so `v1` thresholds are never mixed with `v2` severity/explanations. Exposed `Transitions` and `TotalOccurrencesForEvidence` on `MonitoringAlertDetailDto` and rendered the append-only transition table in `MonitoringAlertsPage.tsx`. | `P756_F02_F03_F04_F05_F06_...`, `MonitoringDetectorTests`, `PG-141.6` (real PostgreSQL 16 partial unique index + >=4 append-only transitions), and Playwright `alert-transition-history` assertion. |
| **P756-F04 — Truthful Evaluation Completeness & Freshness** | Added `LastSuccessfulEvaluationAtUtc` on `MonitoringRule` (preserved intact when later evaluations fail). Added distinct outcomes `PartiallyEvaluatedNoAlerts` and `PartiallyEvaluatedAlertsActive` so `EvaluatedNoAlerts` is NEVER reported when `insufficientEvidenceCount > 0`. Added per-rule applicability and freshness accounting on `MonitoringOverviewDto` (`ApplicableRuleCount`, `OutOfWindowRuleCount`, `StaleRuleCount`, `UnevaluatedRuleCount`, `FailedRuleCount`, `PartiallyEvaluatedRuleCount`, `FreshnessThresholdMinutes`), ensuring one fresh rule never masks stale, failed, or unevaluated rules (`PartialEvaluationFailure`, `PartiallyEvaluated`, `StaleEvaluation`). Unified failure recording (`EvaluateWithFailureRecordingAsync`) across single-rule, scope-wide, and scheduled evaluations. | `P756_F02_F03_F04_F05_F06_...` (fresh + stale rule -> `IsStale == true`, `StaleRuleCount >= 1`), `MonitoringAlertsPage.tsx` updated KPIs & banners. |
| **P756-F05 — Monitoring Ownership & Confidentiality** | Added fail-closed `ValidateActiveBusinessScopeAsync` requiring active non-deleted `Client`, active non-deleted `Facility`, and active non-revoked `ClientFacilityAccess` at create, update, manual evaluation, AND scheduled worker evaluation (revalidated inside `WithRuleLock`). Restricted `WorkforceUtilizationPercent` (`FacilityWide`) from Client and client-confined Staff callers. Restricted `SpaceCubeUtilizationPercent` strictly to `s.ClientId == rule.ClientId` (never widening to `ClientId == null` shared capacity). Preserved domain confidentiality filtering (`Workforce`, `TransportationFinancial`, `ProfitabilityFinancial`) and live DB permission revocation. | `P756_F02_F03_F04_F05_F06_...` (revoked access -> `ForbiddenException`, shared `ClientId == null` space snapshot excluded), `PG-141.5`, `PG-141.8` (revoked `ClientFacilityAccess` -> HTTP `403`). |
| **P756-F06 — Stable Evidence Identity & Metric-Specific Freshness** | Replaced replaceable summary DB row IDs with compact, deterministic business evidence keys (`<= 71` chars within `varchar(100)`, scoped by composite FK & partial unique index `(rule_id, evidence_key)`): `stock:{ItemId:N}:{LocationId:N}`, `shipment:{ShipmentId:N}`, `sla:{ShipmentId:N}`, `freight:{Carrier}:{yyyyMMdd}:{Curr}`, `workforce:{LocalDate}`, `prof_margin:{yyyyMMdd}:{Curr}`, `prof_contrib:{yyyyMMdd}:{Src}->{Tgt}`, `space:{yyyyMMdd}`. Preserved current-state stock & long-running elapsed shipment transit without discarding old `UpdatedAt`, while tagging analytical projections older than `StaleProjectionDays` as `StaleProjection` without auto-resolving active alerts on missing/stale evidence. | `P756_F02_F03_F04_F05_F06_...` (replacing `DailyClientProfitabilityPartition` row with new DB ID -> 0 duplicates), `PG-141.7` (real PostgreSQL 16 partition replacement dedup). |
| **P756-F07 — Deterministic Acceptance Verification** | Expanded `.NET` suite (`1,720 / 1,720`), PostgreSQL `PG-141.1`–`PG-141.8`, Vitest (`174 / 174`), and `e2e-live/phase756-live-monitoring-alerts.spec.ts` (20/20 live Playwright scenarios including NP-to-US browser facility switching, immutable `alert-transition-history` UI verification, and all 4 tabs exercised at `1440×900`, `1024×768`, `768×1024`, and `375×812`). | CI Workflow `#541` (Run `49502166389`, Attempt 1): **3 / 3 PASSED**. |

---

## 3. Metric-Specific Time, Calendar & Freshness Contracts

| Metric | Time / Calendar Basis | Stable Business Key | Freshness Contract |
| --- | --- | --- | --- |
| `StockAvailable`, `DamagedStockPercent` | Current operational inventory state | `stock:{ItemId:N}:{LocationId:N}` | `AuthoritativeCurrentStock` (never discarded solely due to old `UpdatedAt`) |
| `ShipmentTransitHours` | Continuous UTC elapsed time (`now - DispatchedAtUtc`) | `shipment:{ShipmentId:N}` | `AuthoritativeElapsedTime` (no artificial business-calendar distortion) |
| `SlaLateHours` | Authoritative `CarrierSlaComplianceRecord` (`Evaluated` only, using configured facility/country calendars) | `sla:{ShipmentId:N}` | `AuthoritativeBusinessCalendarSla` (indeterminate/unknown SLA never breaches) |
| `FreightVariancePercent` | UTC analytical date (`CostAssessedAtUtc.Date` / `DateUtc`) | `freight:{Carrier}:{yyyyMMdd}:{Curr}` | `AuthoritativeMatchedFreight` / `ProjectedSummaryVariance` / `StaleProjection` (>7d) |
| `WorkforceUtilizationPercent` | `FacilityLocalDate` (reusing Phase 7.5.3 configured timezone & overnight continuation) | `workforce:{LocalDate}` | `AuthoritativeFacilityAggregate` / `PartialFacilityCoverage` / `StaleProjection` (>7d) |
| `ProfitabilityContributionMarginPercent`, `ProfitabilityNetContributionAmount` | Canonical UTC analytical date (`DateUtc.Date`) + strict `ValuationDateUtc` FX boundary | `prof_margin:{yyyyMMdd}:{Curr}` / `prof_contrib:{yyyyMMdd}:{Src}->{Tgt}` | `PartialContribution` / `StaleProjection` (>7d) |
| `SpaceCubeUtilizationPercent` | UTC daily snapshot (`DateUtc.Date`, strictly client-scoped) | `space:{yyyyMMdd}` | `AuthoritativePhysicalCapacity` / `StaleProjection` (>7d) |

---

## 4. Changed Files & Migrations

- **Domain & Application:**
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/MonitoringRule.cs`
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IApplicationDbContext.cs`
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IMonitoringService.cs`
- **Infrastructure & Persistence:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/ApplicationDbContext.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/MonitoringConfiguration.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261215082556_Phase756_ImmutableAlertHistoryAndStableIdentity.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261215082556_Phase756_ImmutableAlertHistoryAndStableIdentity.Designer.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/ApplicationDbContextModelSnapshot.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/MonitoringService.cs`
- **Frontend:**
  - `src/UI/Nexus3PLFrontend/src/types/monitoringAnalytics.ts`
  - `src/UI/Nexus3PLFrontend/src/pages/analytics/Monitoring/MonitoringAlertsPage.tsx`
- **Tests & Verification:**
  - `tests/Warehouse3PL.UnitTests/Analytics/Phase756MonitoringAndAlertsTests.cs`
  - `tests/Warehouse3PL.UnitTests/Analytics/MonitoringDetectorTests.cs`
  - `tests/Warehouse3PL.UnitTests/Analytics/Phase68MonitoringResilienceTests.cs`
  - `tests/Warehouse3PL.UnitTests/Analytics/TransportationAnalyticsApiTests.cs`
  - `tests/verification/Phase73PostgresCheck/Phase756MonitoringAndAlertsPostgresCheck.cs`
  - `src/UI/Nexus3PLFrontend/e2e-live/phase756-live-monitoring-alerts.spec.ts`

---

## 5. Remaining Limitations & Stop Gate

- **Production Scheduler Activation:** `Monitoring:Enabled` remains `false` by default; scheduled background activation is deferred to Phase 8.
- **External Notification Channels:** Email/SMS/webhook delivery remains behind disabled D2/D5 production gates; alerts are persisted internally only.
- **Stop Gate:** All consolidated findings (`P756-F01`–`P756-F07`) are resolved and verified **3/3 GREEN** in CI Workflow `#541` (Run `49502166389`, Attempt `1`, SHA `36474a921233a224794ef7b5cb27f8e6602f3a18`). Execution is **STOPPED** at the **Phase 7.5.6 Independent Acceptance Gate**. Phase 7.5.7 and Phase 8 have not been started.

---

## Targeted Final Residual Acceptance Closure (`P756-F02-R01`, `P756-F04-R01`, `P756-F05-R01`, `P756-F06-R01`)

### 1. Summary of Residual Corrections (Zero New Migrations)

| Finding | Correction Implemented | Primary Files |
|---|---|---|
| **`P756-F02-R01`** — Cross-date freight variance evidence matching | Replaced single-day `CarrierCostRecords` grouping with cross-period shipment/package resolution: identifies candidate `ShipmentId`s with activity in `[cutoff, now]`, loads complete cross-period records for those shipments, groups by `(ShipmentId, PackageId ?? Guid.Empty)` to preserve independent charge components, deduplicates lifecycle replacements (`Reconciled` > `ActualConfirmed` > `Invoiced`), matches authoritative `Estimated` quotes across dates (including quotes prior to `cutoff`) against the winning actual in the same active native currency, attributes deterministically to `winningActual.CostAssessedAtUtc` inside `[cutoff, now]`, excludes zero-quote denominators and inactive/mismatched currencies as insufficient evidence, and uses compact stable keys `freight:{ShipmentId:N}:{pkg8\|shp}:{Curr}` (`<= 53` chars). Reclassified `CarrierFreightCostSummaries` fallback explicitly as `UnverifiedSummaryVariance` (`<= 32` chars, never `AuthoritativeMatchedFreight`) so equal quoted/billed counts are never treated as proof of shipment-level identity. | `MonitoringService.cs` |
| **`P756-F04-R01` & `P756-F06-R01`** — Stale evidence lifecycle & freshness semantics | Partitioned observations into `freshObservations` and `staleObservations` (`EvidenceAvailabilityStatus == "StaleProjection"`). Stale analytical observations are counted in `InsufficientEvidenceCount` and excluded from the alert lifecycle loop so they never create alerts, auto-resolve active alerts, reopen closed occurrences, or overwrite `ObservedValue` / `LastObservedAtUtc`. When only stale projections exist, emits `Outcome = "StaleEvidenceOnly"` and `LastEvaluationStatus = "StaleEvidenceOnly"` without advancing `LastSuccessfulEvaluationAtUtc`. `GetOverviewAsync` classifies `StaleEvidenceOnly` rules under `StaleRuleCount` / `StaleEvaluation`. Current-state operational metrics (`StockAvailable`, `DamagedStockPercent`, `ShipmentTransitHours`, `SlaLateHours`) remain unaffected. Updated `MonitoringAlertsPage.tsx` outcome badges, filter options, and stale-evaluation banner. | `MonitoringService.cs`, `MonitoringAlertsPage.tsx` |
| **`P756-F05-R01`** — Effective `ClientFacilityAccess` boundary & protected pre-publication revalidation | Updated `ValidateActiveBusinessScopeAsync` to require `a.EffectiveDate <= asOfUtc` in addition to `Status == Active` and `!RevokedAtUtc.HasValue`, rejecting future-effective relationships until their effective date arrives. Added protected pre-publication business-scope revalidation immediately before `db.SaveChangesAsync(ct)` in `EvaluateCoreAsync` (with an `internal` `BeforePublishHook` seam exposed via `InternalsVisibleTo` for deterministic testing): if access is revoked during an in-flight evaluation, pending `MonitoringAlert` and `MonitoringAlertTransition` mutations are detached/reverted, zero alerts are published, and a `Failed` evaluation run is recorded without advancing `LastSuccessfulEvaluationAtUtc`. | `MonitoringService.cs`, `Warehouse3PL.Infrastructure.csproj` |

### 2. Targeted Residual Verification Evidence

- **Implementation SHA (CI-Verified):** `7a70e34893b21d6fad2f07b86b6efd1c1e7d8329`
- **GitHub Actions CI Workflow:** `#547`, Run `49535808329`, Attempt `1`, **3/3 Jobs Passed**:
  - `.NET Unit & Security Regression Tests` (`152511669480`): **success** — **1,723 / 1,723 passed** (0 failed, 0 skipped), including 3 new exact-value residual tests in `Phase756MonitoringAndAlertsTests.cs` (`P756_F02_R01_CrossDateFreightVariance_*`, `P756_F04_R01_F06_R01_StaleEvidence_*`, `P756_F05_R01_FutureEffectiveAccessDenied_*`).
  - `rollback-retry` (`152511668966`): **success** — PostgreSQL 16 + Redis 7 verification **`PG-1` through `PG-141.11`**, including:
    - **`PG-141.9`**: Cross-date NPR freight variance (`Day -5` NPR 1,000 `Estimated` quote vs `Day 0` NPR 1,300 `Reconciled` actual -> exact `+30%`, `AuthoritativeMatchedFreight`).
    - **`PG-141.10`**: Stale analytical evidence lifecycle (`StaleEvidenceOnly` preserves active alert, `ObservedValue = 90`, and `LastSuccessfulEvaluationAtUtc`).
    - **`PG-141.11`**: Future-effective `ClientFacilityAccess` HTTP 403 rejection + deterministic revocation before publication via independent PostgreSQL `DbContext` -> `0` alerts, `0` transitions, `Failed` evaluation run.
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`152511669392`): **success** — **20 / 20 passed**.
- **Frontend Verification (Local):**
  - `npx tsc --noEmit`: **0 errors**
  - `npx vitest run --maxWorkers=2`: **25 / 25 files (175 / 175 tests) passed** (including new `StaleEvaluation` / `StaleEvidenceOnly` test in `monitoring-alerts.test.tsx`)
  - `npm run build`: **succeeded cleanly**
- **Migrations & Gates:**
  - Zero new migrations introduced.
  - `Monitoring:Enabled = false`, external notification channels remain disabled, D2/D5 production gates remain disabled.
  - `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`.
  - All user-owned artifacts preserved untouched.
- **Stop Gate:** All targeted final residual findings (`P756-F02-R01`, `P756-F04-R01`, `P756-F05-R01`, `P756-F06-R01`) were addressed and initially verified **3/3 GREEN** in CI Workflow `#547` (Run `49535808329`, Attempt `1`, SHA `7a70e34893b21d6fad2f07b86b6efd1c1e7d8329`).

---

## Independent Review Follow-Up Hardening (Freight Identity, Mixed Evidence & PostgreSQL Publication Fence)

Following independent inspection of the three remaining acceptance review questions against `7a70e34893b21d6fad2f07b86b6efd1c1e7d8329`, two production hardening gaps and one explicit regression gap were identified, corrected, and verified **3/3 GREEN** in CI Workflow `#549` (Run `49774959453`, Attempt `1`):

| Review Question | Verified Behavior / Hardening Implemented | Regression Proof |
|---|---|---|
| **1. Freight identity (`P756-F02-R01`)** — truncated package key & shipment/package double-counting | Replaced `[..8]` truncation with full 32-char `PackageId:N` (`freight:{ShipmentId:N}:{PackageId:N}:{Curr}` = 77 chars `<= varchar(100)`), eliminating prefix collisions between distinct packages. Added shipment-vs-package granularity reconciliation (`TryResolveFreightUnitObservation` + `TryResolveCrossGranularityShipmentObservation`): pure shipment-level and pure package-level shipments evaluate cleanly; when BOTH `PackageId == null` and `PackageId != null` records exist on one shipment, matched package pairs suppress redundant shipment-level duplicates (and vice versa), while cross-granularity complements (e.g., shipment-level `Estimated` quote + package-level actuals) aggregate once as `freight:{ShipmentId:N}:shp:{Curr}` — never double-counted. | `P756_F02_R01_CrossDateFreightVariance_*` (identical 8-char prefix packages `abcdef01-...01` / `abcdef01-...02` emit 2 distinct 77-char alerts; redundant `shp` + `pkg` emits package units only without `shp` double-count; cross-granularity emits 1 alert at `+32%`) |
| **2. Mixed fresh/stale evidence (`P756-F04-R01` & `P756-F06-R01`)** — indirect auto-resolution across mixed evidence | `EvaluateCoreAsync` partitions `observations` into `freshObservations` (`EvidenceAvailabilityStatus != "StaleProjection"`) and `staleObservations` (`EvidenceAvailabilityStatus == "StaleProjection"`), executing the breach/auto-resolve loop strictly over `freshObservations` while counting `staleObservations` in `InsufficientEvidenceCount`. All analytical metrics key by observation date (`space:{yyyyMMdd}`, `prof_margin:{yyyyMMdd}:...`, `prof_contrib:{yyyyMMdd}:...`, `workforce:{FacilityLocalDate}`, `freight:{carrier}:{yyyyMMdd}:{curr}`) or unique shipment/package unit (`freight:{ShipmentId:N}:{unit}:{Curr}`), so fresh observations never share an `EvidenceKey` with or auto-resolve stale alerts, and `GetOverviewAsync` classifies mixed-outcome rules as `PartiallyEvaluated` (or `StaleEvaluation` when stale-only). | `P756_F04_R01_F06_R01_StaleEvidence_*` Step D: same evaluation containing stale Day -10 non-breach (active alert at 90%), stale Day -9 breach (95%), and fresh Day -1 non-breach (40%) evaluates only Day -1, leaves Day -10 alert `Active`, creates zero Day -9 alerts, and returns `PartiallyEvaluatedNoAlerts` / `Overview.EvaluationState = "PartiallyEvaluated"` |
| **3. Authorization concurrency (`P756-F05-R01`)** — PostgreSQL publication fence between revalidation and commit | Upgraded `ValidateActiveBusinessScopeAsync(..., acquirePublicationFence: true)` inside `WithRuleLock`'s transaction on Npgsql/PostgreSQL to acquire canonical shared advisory locks (`pg_advisory_xact_lock_shared` on `CLIENT_LIFECYCLE:{clientId:N}`, `FACILITY_LIFECYCLE:{facilityId:N}`, `CLIENT_FACILITY_ACCESS:{clientId:N}:{facilityId:N}` matching `ApplicationDbContext.ExecuteWithClientFacilityAccessLockAsync`) plus PostgreSQL row-level `SELECT * FROM ... FOR SHARE` locks on `facilities`, `clients`, and `client_facility_access`, held until `COMMIT`. Concurrent revocations serialize cleanly; any uncommitted revocation commits first while the fence blocks, causes revalidation on the freshly locked row to return `false`, detaches/reverts pending alert/transition mutations, and records `Outcome = "Failed"` with zero alerts published. | **`PG-141.12`** (PostgreSQL 16): true 2-connection concurrent test (`Tx1` holds uncommitted revocation under `ExecuteWithClientFacilityAccessLockAsync`; `Tx2` blocks behind the publication fence; upon `Tx1` commit, `Tx2` fails closed with `0` alerts, `0` transitions, and `Outcome = "Failed"`) |

### Updated Final Residual Verification Evidence

- **CI-Verified Implementation SHA:** `04bcbf55966f587506307745b83c059d91298ecd`
- **GitHub Actions CI Workflow:** `#549`, Run `49774959453`, Attempt `1`, **3/3 Jobs Passed**:
  - `.NET Unit & Security Regression Tests` (`153343041313`): **success** — **1,723 / 1,723 passed** (0 failed, 0 skipped).
  - `rollback-retry` (`153343041096`): **success** — PostgreSQL 16 + Redis 7 verification **`PG-1` through `PG-141.12`**.
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`153343040600`): **success** — **20 / 20 passed**.
- **Frontend Verification (Local, unchanged since `7a70e34`):** `npx tsc --noEmit` (0 errors), `npx vitest run --maxWorkers=2` (**25 / 25 files, 175 / 175 passed**), `npm run build` clean.

---

## Targeted Terminal Residual Closure (`P756-F02-R02` — Cross-Granularity Cohort Completeness, Composite Freshness & Legacy 8-Char Key Compatibility)

### 1. Summary of Terminal Corrections (Zero New Migrations)

| Component | Correction Implemented | Primary Files |
|---|---|---|
| **Authoritative cross-granularity cohort completeness** | Updated `MonitoringService` freight evaluation to load authoritative non-deleted `Shipments` and `Packages` for `candidateShipmentIds` (`ClientId` & `FacilityId` scoped). `TryResolveCrossGranularityShipmentObservation` now requires an active non-deleted shipment, a non-empty expected `Package` cohort, no foreign/unlinked `PackageId`s in `pkgOnly`, **100% coverage of every expected `PackageId`** when aggregating package-level actuals against a shipment-level quote (preventing partial `-40%` false observations while waiting on pending packages), AND **100% coverage of every expected `PackageId`** in the reverse cross-granularity direction (package-level `Estimated` quotes against a shipment-level actual). Incomplete cohorts fail closed as `InsufficientEvidence` without creating, mutating, or auto-resolving alerts. | `MonitoringService.cs` |
| **Composite observation freshness guard** | Changed `TryResolveCrossGranularityShipmentObservation` freshness classification from `maxActualUtc` to `minActualUtc`: whenever any package actual in the composite cohort has `CostAssessedAtUtc.Date < staleProjectionCutoff`, the composite observation is classified as `"StaleProjection"` (`EvidenceTimestampUtc = minActualUtc`) and routed into `staleObservations` / `InsufficientEvidenceCount`, ensuring a single recent package actual can never mask stale components. | `MonitoringService.cs` |
| **Backward compatibility for legacy 8-char package evidence keys** | Attached `LegacyEvidenceKey` (`freight:{ShipmentId:N}:{pkg[..8]}:{Curr}`) to `Observation` while preserving full 32-char `PackageId:N` primary keys (`77` chars `<= varchar(100)`). During `EvaluateCoreAsync`, active and closed historical alerts with matching unclaimed `LegacyEvidenceKey` values are deduplicated on continuing breaches, auto-resolved cleanly on recovery, or referenced for sequential `OccurrenceNumber` / cooldown checks on supersession/recurrence **without rewriting immutable historical `EvidenceKey` values**; `ReopenAlertAsync` also prevents reopening a historical 8-char occurrence while a newer equivalent 32-char occurrence is active. | `MonitoringService.cs` |

### 2. Terminal Verification Evidence (`P756-F02-R02`)

- **CI-Verified Implementation SHA:** `5a78c7f378be1d94dd43ca4e037f5a4545173429`
- **GitHub Actions CI Workflow:** `#551`, Run `49780790872`, Attempt `1`, **3/3 Jobs Passed**:
  - `.NET Unit & Security Regression Tests` (`153363246210`): **success** — **1,724 / 1,724 passed** (0 failed, 0 skipped), including new test `P756_F02_R02_CrossGranularityCompleteness_CompositeStaleProtection_AndLegacyEightCharKeyCompat` covering complete cohort (`+32%`), missing package actual (insufficient + active alert preserved), missing package quote in reverse cross-granularity (insufficient), mixed Day `-10` stale + Day `0` fresh composite actuals (`StaleProjection` -> `StaleEvidenceOnly`), package 8-char prefix collision & double-counting preservation, and legacy 8-char `EvidenceKey` deduplication/auto-resolution/recurrence transition without mutating immutable historical rows.
  - `rollback-retry` (`153363246199`): **success** — PostgreSQL 16 + Redis 7 verification **`PG-1` through `PG-141.13`**, including new check **`PG-141.13`** verifying incomplete vs completed (`+32%`) cross-granularity cohorts, mixed fresh/stale composite suppression, and legacy 8-char key deduplication cleanly on PostgreSQL 16.
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`153363245713`): **success** — **20 / 20 passed**.
- **Baselines & Gates Preserved:** Zero new migrations; `main` & `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; all user-owned artifacts untouched; `Monitoring:Enabled = false` and external notification/production gates remain disabled.
- **Stop Gate:** `P756-F02-R02` cross-granularity cohort completeness, composite freshness, and unambiguous legacy compatibility were verified in CI Workflow `#551` (`5a78c7f378be1d94dd43ca4e037f5a4545173429`), leaving only the ambiguous legacy 8-char prefix compatibility exception.

---

## Ambiguous Legacy-Key Compatibility Exception Closure

### 1. Exception Resolved (Zero New Migrations)

- **Requirement:** Allow automatic legacy 8-character package `EvidenceKey` matching (`freight:{ShipmentId:N}:{prefix8}:{Curr}`) **only** when the historical identity maps unambiguously to one single package; preserve ambiguous historical records (where `>= 2` packages on the shipment share the same 8-character prefix) untouched for manual reconciliation rather than guessing ownership.
- **Implementation ([MonitoringService.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/MonitoringService.cs)):**
  - Across **both** `CarrierCostRecords` (`pkgOnly`) and authoritative `db.Packages` (`expectedPackagesByShipment`) for each shipment, any 8-character `PackageId` prefix mapped to `> 1` distinct package GUID is recorded in `ambiguousPkgPrefixes` and `ambiguousLegacyPrefixesForRule`.
  - When emitting package-level freight observations in `TryResolveFreightUnitObservation(..., allowLegacyKeyCompat)`, `LegacyEvidenceKey` is populated **only** when `!ambiguousPkgPrefixes.Contains(prefix8)`; colliding packages receive `LegacyEvidenceKey = null` and evaluate independently under their full 32-character `PackageId:N` keys.
  - Consequently, neither a non-breaching colliding package (e.g., `+5%`) nor a breaching sibling (e.g., `+40%`) can hijack, overwrite, supersede, or auto-resolve an ambiguous historical 8-character alert — even if only one sibling has cost records in the active evaluation window while the other exists on `db.Packages`.
  - Open (`IsActiveOccurrence == true`) ambiguous historical alerts remain intact for manual reconciliation (`Acknowledge` / `Resolve` / `Dismiss`) and count toward `InsufficientEvidenceCount`, ensuring truthful `PartiallyEvaluated*` completeness rather than `EvaluatedNoAlerts` while unresolved. Once manually resolved, subsequent evaluations run cleanly under unambiguous full 32-character package identities.

### 2. Verification Evidence (`b767fe61cf704dd5197755ab58d03d74d3005e66`)

- **CI-Verified Implementation SHA:** `b767fe61cf704dd5197755ab58d03d74d3005e66`
- **GitHub Actions CI Workflow:** `#554`, Run `49788342555`, Attempt `1`, **3/3 Jobs Passed**:
  - `.NET Unit & Security Regression Tests` (`153389163921`): **success** — **1,725 / 1,725 passed** (verified locally and in CI), including `P756_F02_R02_AmbiguousLegacyEightCharKey_PreservedForManualReconciliation_AndNeverAutoResolvedByCollidingPackage` covering: (a) non-breaching `+5%` `abcdef01-...0002` evaluated alone while `abcdef01-...0001` exists on shipment -> ambiguous legacy alert stays `Active` untouched (`autoResolved == 0`, `PartiallyEvaluatedNoAlerts`); (b) adding `+40%` `abcdef01-...0001` creates its own 32-char alert leaving legacy alert untouched; (c) manual resolution restores normal full-key `EvaluatedNoAlerts`; and (d) unambiguous legacy deduplication/auto-resolution continues passing.
  - `rollback-retry` (`153389164015`): **success** — PostgreSQL 16 + Redis 7 **`PG-1` through `PG-141.13`**, including `PG-141.13` Step 3 verifying that non-breaching `feedbeef-...0002` (`+5%`) never auto-resolves an active ambiguous `feedbeef` legacy alert on PostgreSQL 16 (`autoResolved == 0`, `PartiallyEvaluatedNoAlerts`, `ObservedValue == 40`, `OccurrenceCount == 1`).
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`153389163425`): **success** — **20 / 20 passed**.
- **Preserved Constraints:** Zero new migrations; `main` & `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; all user-owned artifacts untouched; `Monitoring:Enabled = false` and external notification/production gates remain disabled.
- **Stop Gate:** The sole remaining compatibility exception is resolved and verified **3/3 GREEN** in CI Workflow `#554`.

---

## Formal Independent Acceptance & Closure

- **Final Independent Acceptance:** **PASSED**
- **Accepted Implementation SHA:** `b767fe61cf704dd5197755ab58d03d74d3005e66`
- **Accepted CI Workflow:** `#554`, Run `49788342555`, Attempt `1`, **3/3 Jobs PASSED** (`.NET`: `1,725/1,725`, `rollback-retry`: `PG-1` through `PG-141.13`, `Live Backend Playwright`: `20/20`)
- **All Findings & Residual Exceptions:** **CLOSED** (`P756-F01` through `P756-F07`, `P756-F02-R01`, `P756-F02-R02`, `P756-F04-R01`, `P756-F05-R01`, `P756-F06-R01`, and final ambiguous legacy package identity compatibility exception)
- **Outstanding Blocking Findings:** None
- **Next Stage Authorization:** **Phase 7.5.7 — Decision Intelligence & Control Tower** execution authorization granted (`Monitoring:Enabled = false`, external notification channels disabled, `main`/`origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`).
