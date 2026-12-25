# Phase 7.5.6 — Monitoring & Alerts Implementation Report

## 1. Starting Accepted Baseline

- **Repository:** `Umesh1200/3PL_Warehouse_Logistics`
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Starting Accepted Phase 7.5.5 Implementation SHA:** `972b0e95f55b3e3cf88b2b59b4fb16a84fba7903`
- **Starting Accepted Phase 7.5.5 Documentation HEAD:** `0f05973ce566788d0e059a3818d65d2351c6cacb`
- **Phase 7.5.5 Formal Closure:** Recorded in `docs/Phase7_5_5_Consolidated_Profitability_And_Cost_To_Serve_Acceptance_Remediation_Report.md`.
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged).

---

## 2. Existing Monitoring Capability Discovery & Frontend Integration Matrix

Prior to Phase 7.5.6, the backend contained a Phase 6.6 baseline (`MonitoringRule`, `MonitoringAlert`, `MonitoringService`, `MonitoringController`, `MonitoringEvaluationWorker` disabled by default) with 5 operational/freight metrics, strict `GreaterThan`/`LessThan` comparisons, basic Acknowledge/Resolve, and Phase 7.5.1A DB-authoritative `TransportationAnalyticsAuthorization`. No Monitoring & Alerts frontend existed, no evaluation history table or freshness/versioning/effective-date metadata existed, `FreightVariancePercent` lacked native-currency snapshot/filtering, and restricted Workforce/Profitability/TransportationFinancial domains had no metric-level confidentiality enforcement.

| Capability | Backend Endpoint | Auth & Permissions | Frontend Tab / Control |
| --- | --- | --- | --- |
| Monitoring Overview & Evaluation State | `GET /api/v1/analytics/monitoring/overview` | `analytics:monitoring:view` + SQL domain filter | Tab 1: Monitoring Overview (`MonitoringAlertsPage.tsx`) |
| Rule Inventory (Versioned & Scoped) | `GET /api/v1/analytics/monitoring/rules` | `analytics:monitoring:view` + SQL domain filter | Tab 3: Monitoring Rules & Thresholds |
| Create Monitoring Rule | `POST /api/v1/analytics/monitoring/rules` | `analytics:monitoring:manage` + source domain perm | Tab 3: Create Rule Modal |
| Update Rule (Increments `RuleVersion`) | `PUT /api/v1/analytics/monitoring/rules/{id}` | `analytics:monitoring:manage` + source domain perm | Tab 3: Edit Rule Modal |
| Enable / Disable Rule | `PUT /api/v1/analytics/monitoring/rules/{id}/enabled` | `analytics:monitoring:manage` + source domain perm | Tab 3: Enable / Disable Toggle |
| Manual Single-Rule Evaluation | `POST /api/v1/analytics/monitoring/rules/{id}/evaluate` | `analytics:monitoring:evaluate` or `manage` + domain perm | Tab 3: Evaluate Button |
| Manual Scope Evaluation | `POST /api/v1/analytics/monitoring/evaluate-scope` | `analytics:monitoring:evaluate` or `manage` | Header Action: Evaluate Scope Rules |
| Alert List & History (Filtered & Paged) | `GET /api/v1/analytics/monitoring/alerts` | `analytics:monitoring:view` + SQL domain filter | Tab 2: Active Alerts & Alert History |
| Alert Detail & Immutable Snapshot | `GET /api/v1/analytics/monitoring/alerts/{id}` | `analytics:monitoring:view` + source domain perm (`403` if denied) | Tab 2: Alert Detail & Lifecycle Modal |
| Acknowledge Alert | `POST /api/v1/analytics/monitoring/alerts/{id}/acknowledge` | `analytics:monitoring:alerts:manage` or `manage` + domain perm | Tab 2 Modal: Acknowledge |
| Resolve Alert (Mandatory Notes) | `POST /api/v1/analytics/monitoring/alerts/{id}/resolve` | `analytics:monitoring:alerts:manage` or `manage` + domain perm | Tab 2 Modal: Resolve |
| Reopen Alert (Mandatory Reason) | `POST /api/v1/analytics/monitoring/alerts/{id}/reopen` | `analytics:monitoring:alerts:manage` or `manage` + domain perm | Tab 2 Modal: Reopen |
| Dismiss / Suppress Alert (Mandatory Reason) | `POST /api/v1/analytics/monitoring/alerts/{id}/dismiss` | `analytics:monitoring:alerts:manage` or `manage` + domain perm | Tab 2 Modal: Dismiss (Suppress) |
| Persisted Evaluation Run History | `GET /api/v1/analytics/monitoring/evaluations` | `analytics:monitoring:view` + SQL domain filter | Tab 4: Evaluation History & Evidence |

---

## 3. Integrated Frontend Architecture

- **Route:** `/app/analytics/monitoring` wired in `src/UI/Nexus3PLFrontend/src/App.tsx`.
- **Navigation:** Added **Monitoring & Alerts** under `INTELLIGENCE & OVERSIGHT` in `src/UI/Nexus3PLFrontend/src/components/layout/Sidebar.tsx` (`permissions: ['analytics:monitoring:view']`, `allowedUserTypes: [UserType.Staff, UserType.Client]`).
- **Reused Components:** `AppShell`, `AuthContext`, `FacilityContext`, `PermissionGuard`, `apiClient`, `AnalyticsFilterBar`, `AnalyticsKpiCard`, `FreshnessBadge`, `AnalyticsMethodologyNotice`, `AnalyticsLoadingState`, `AnalyticsEmptyState`, `AnalyticsErrorState`, `HorizontalBarChart` (with accessible Table Equivalent toggle), `Modal`, `StatusBadge`, `AppIcon`, and existing CSS tokens (`analytics.css`, `tokens.css`). Zero Tailwind and zero external charting libraries added.
- **New Frontend Files:**
  - `src/UI/Nexus3PLFrontend/src/types/monitoringAnalytics.ts`
  - `src/UI/Nexus3PLFrontend/src/services/monitoringAnalyticsApi.ts`
  - `src/UI/Nexus3PLFrontend/src/pages/analytics/Monitoring/MonitoringAlertsPage.tsx`
- **Scope-Switch Isolation:** Keyed container (`scopeKey = facilityId:effectiveClientId:windowDays`), immediate state reset of overview/alerts/rules/evaluations/filters/modals/forms on scope switch, `AbortController` cancellation, and monotonic sequence/scope-ref fencing preventing delayed responses or obsolete mutations from populating a newly selected facility/client.

---

## 4. Supported Rule Types, Dynamic Thresholds, Versioning & Analytical Sources

### Supported Metrics & Domain Integration
1. **Inventory (`StockAvailable`, `DamagedStockPercent`):** Evaluates authoritative `StockOnHand` quantities; missing/zero `TotalQuantity` denominators increment `InsufficientEvidenceCount` and never trigger false breaches.
2. **Space & Slotting (`SpaceCubeUtilizationPercent`):** Evaluates authoritative physical `DailyInventoryUtilizationSnapshots.VolumetricCubeFillPercent` where `TotalCapacityCubicMeters > 0` (advisory only; never treats simulated slotting savings as realized).
3. **Workforce (`WorkforceUtilizationPercent`):** Evaluates facility-day aggregates of `DailyWorkerProductivitySummaries` strictly where `HasAuthoritativeSchedule == true && TotalShiftMinutes > 0`. Unscheduled/missing attendance rows never trigger underperformance, and worker PII/wages are never disclosed.
4. **Transportation (`ShipmentTransitHours`, `SlaLateHours`, `FreightVariancePercent`):**
   - `SlaLateHours` strictly requires `SlaPolicyId != null && EvaluationStatus == SlaEvaluationStatus.Evaluated`; indeterminate/unknown SLA records increment `InsufficientEvidenceCount` and never trigger false breaches.
   - `FreightVariancePercent` evaluates dimensionless variance within matching native source `Currency` (`NPR`, `USD`, `EUR`), recording `CurrencyCodeSnapshot` and optional native-currency filtering.
5. **Profitability (`ProfitabilityContributionMarginPercent`, `ProfitabilityNetContributionAmount`):**
   - Consumes canonical `DailyClientProfitabilityPartitions` exclusively (never legacy zero fallbacks or incomplete contribution).
   - `ProfitabilityNetContributionAmount` validates `ThresholdCurrencyCode` fail-closed against active `CurrencyMaster`; cross-currency observations convert strictly via active, effective-dated `FxRateRecord` (`FxRateApprovalStatus.VerifiedApproved`, `MidRate / UnitMultiplier`) with explicit `FxProvenanceSnapshot`. Missing/unapproved FX increments `InsufficientEvidenceCount` and refuses incompatible comparison.

### Dynamic Threshold Validation, Effective Dates & Versioning
- Supported operators: `GreaterThan` (`>`), `LessThan` (`<`), `GreaterThanOrEqual` (`>=`), `LessThanOrEqual` (`<=`).
- `ThresholdUnit` is validated against the metric (`Units`, `Percent`, `Hours`, `CurrencyAmount`); currency codes are forbidden on non-monetary metrics and required/validated against active `CurrencyMaster` on monetary metrics.
- `EffectiveFromUtc` / `EffectiveToUtc` windows skip out-of-window rules (`SkippedOutOfEffectiveWindow`) without clearing existing active alerts.
- Editing threshold/operator/severity/currency/window/cooldown increments `RuleVersion` while historical `MonitoringAlert` rows preserve immutable evaluation-time snapshots (`RuleVersionSnapshot`, `RuleNameSnapshot`, `MetricSnapshot`, `CategorySnapshot`, `ComparisonSnapshot`, `ThresholdSnapshot`, `ThresholdUnitSnapshot`, `CurrencyCodeSnapshot`, `FxProvenanceSnapshot`).

---

## 5. Alert Identity, Lifecycle, Deduplication, Freshness & Concurrency

- **Identity & Concurrency:** Deduplicated by unique `(RuleId, EvidenceKey)` index in `monitoring_alerts` and serialized across concurrent API/worker evaluations via PostgreSQL transaction advisory lock `pg_advisory_xact_lock` per `RuleId` + `xmin` rowVersion concurrency token.
- **Lifecycle State Machine:** `Active`, `Acknowledged`, `Resolved`, `Dismissed`.
  - `Active -> Acknowledged` (optional note, preserves operator identity/timestamp; never implies operational recovery).
  - `Active | Acknowledged -> Resolved` (mandatory notes <= 1,000 chars).
  - `Active | Acknowledged -> Dismissed` (mandatory reason <= 1,000 chars; explicitly labeled as suppression, not operational recovery).
  - `Resolved | Dismissed -> Active` via `Reopen` (mandatory reason) or fresh breach after `CooldownMinutes`.
  - Repeated or invalid state transitions are rejected with HTTP `400 Bad Request`.
- **Evaluation Lifecycle & Freshness:** Every manual or scheduled evaluation persists an auditable `MonitoringEvaluationRun` in `monitoring_evaluation_runs` and updates `MonitoringRule.LastEvaluatedAtUtc` / `LastEvaluationStatus`. Overview explicitly distinguishes `NoApplicableRules`, `NotEvaluated`, `InsufficientEvidence`, `EvaluationFailed`, `StaleEvaluation`, `EvaluatedNoAlerts`, and `EvaluatedAlertsActive`. Failed rule evaluations never clear previously valid active alerts.
- **Multi-Country Timezone & Notification Gates:** Facility timezone (`Asia/Kathmandu`, `America/New_York`, `Europe/Berlin`, etc.) is validated strictly without silent UTC fallback for invalid timezone strings. `MonitoringEvaluationWorker` remains `Monitoring:Enabled = false` locally (deferred to Phase 8). External notification channels (email/SMS/webhook D2/D5 gates) remain disabled (`NotificationChannelsProductionEnabled = false`).

---

## 6. Authorization & Confidentiality Matrix

- **Registered Permissions (`Permissions.cs`):**
  - `analytics:monitoring:view` (read overview, rules, alerts, alert detail, evaluations)
  - `analytics:monitoring:manage` (create/edit/toggle rules; also satisfies evaluate & alert lifecycle for backward compatibility)
  - `analytics:monitoring:alerts:manage` (granular alert acknowledge/resolve/reopen/dismiss)
  - `analytics:monitoring:evaluate` (granular manual rule & scope evaluation)
- **Domain Confidentiality Enforcement:**
  - `FreightVariancePercent` -> requires `analytics:transportation:financial:view` (Staff/SuperAdmin).
  - `WorkforceUtilizationPercent` -> requires `analytics:workforce:view` (Staff/SuperAdmin).
  - `ProfitabilityContributionMarginPercent`, `ProfitabilityNetContributionAmount` -> requires `analytics:profitability:view` (Staff/SuperAdmin).
  - SQL-side filtering excludes unauthorized domain rules/alerts/evaluations; direct detail/mutation access returns `403 Forbidden`; `Overview.HiddenRestrictedDomains` discloses excluded domains without leaking values.
- **Principals:** `Driver` explicitly denied (`403` API + UI guard); `Client` confined to own `AssignedClientId`, active `ClientFacilityAccess`, and operational non-restricted metrics; `Staff` facility-scoped with read-only `MultiFacilityView`; live DB permission revocation enforced immediately on the same JWT.

---

## 7. Verification Evidence & CI Results

- **Additive EF Core Migration:** `20261214141202_Phase756_MonitoringAndAlertsEnhancements` (additive columns on `monitoring_rules` & `monitoring_alerts` + new `monitoring_evaluation_runs` table).
- **CI-Verified Implementation SHA:** `ab34482e5c08d5d20d4fd531c06593d2e5aa1da0` (preceded by `e430c135682dc934b6ec0bb6402eec58d0d0891d`)
- **GitHub Actions CI Workflow `#538`:** Run `49315305549`, Attempt `1` — **3 / 3 PASSED**
  - `.NET Unit & Security Regression Tests` (Job `151743579747`): **PASSED** (**1,718 / 1,718**, `0` failed, `0` skipped — includes `Phase756MonitoringAndAlertsTests`, `MonitoringApiTests`, `MonitoringDetectorTests`, `Phase68MonitoringResilienceTests`).
  - `rollback-retry` (Job `151743580017`): **PASSED** (**PG-1 through PG-141** on PostgreSQL 16 + Redis 7 — `PG-141.1`..`PG-141.5` verifying NP/NPR, US/USD, DE/EUR + VerifiedApproved FX, concurrent advisory-locked dedup, version increment with immutable snapshots, full lifecycle + invalid transitions, Driver/read-only/confidentiality 403, and live DB permission revocation).
  - `MDM-2.6 Live Backend Playwright E2E` (Job `151743580500`): **PASSED** (**20 / 20** live scenarios — including `e2e-live/phase756-live-monitoring-alerts.spec.ts` covering NP/NPR & US/USD rules, evaluation dedup, version bump & immutable v1 snapshot inspection, read-only & confidential 403, live DB revocation, transient 503 + Retry recovery, alert Acknowledge/Resolve, all 4 tabs, and responsive verification at `1440×900`, `1024×768`, `768×1024`, and `375×812`).
- **Frontend Local Verification:** `tsc --noEmit` clean, Vitest **25 / 25 files (174 / 174 tests)** passed (including `src/test/monitoring-alerts.test.tsx`), `vite build` clean.

---

## 8. Remaining Limitations & Gate Status

- **Production Scheduler Deferred:** `MonitoringEvaluationWorker` remains disabled by default (`Monitoring:Enabled = false`) until Phase 8 production scheduling activation.
- **External Notifications Gated:** All alerts are persisted internally; email/SMS/webhook delivery channels remain behind disabled D2/D5 production gates.
- **User-Owned Artifacts Preserved Untouched:** `ProfitabilityIntelligenceController.cs`, `Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `docs/Phase6_7_8_Discovery.md`, and `mapnav/`.
- **Repository Preservation:** `main` and `origin/main` remain unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- **Gate Status:** Execution is **STOPPED** at the **Phase 7.5.6 Independent Acceptance Gate**. Phase 7.5.7 and Phase 8 have not been started.
