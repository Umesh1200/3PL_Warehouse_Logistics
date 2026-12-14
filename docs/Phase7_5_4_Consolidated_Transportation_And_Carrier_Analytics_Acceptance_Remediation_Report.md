# Phase 7.5.4 — Consolidated Transportation & Carrier Analytics Acceptance Remediation & Final Residual Closure Report (`P754-F01`–`P754-F07`, `P754-F04-R01`, `P754-F06-R01`)

**Status:** **FORMALLY ACCEPTED AND CLOSED** (Independent Acceptance Review Passed; 3/3 GitHub Actions CI GREEN)  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Initial Remediation Baseline:** `275e36828828601900a80501bf1ca4142ec3ebd4` (Workflow #517, Run `49127750588`, 3/3 passed)  
**Accepted Implementation SHA:** `c0993c6689ece4f88868ca2ed823c3640b2c98c2`  
**Accepted Documentation HEAD:** `e41a700016150c61489a00b8842376eca1062602`  
**GitHub Actions CI Evidence:** Workflow **#520**, Run **`49133337727`**, Attempt **1** — **3 / 3 jobs passed (`success`)**  
**Formal Closure Recorded:** All findings (`P754-F01`–`P754-F07`, `P754-F04-R01`, `P754-F06-R01`) accepted; Phase 7.5.5 authorized.  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged)  
**New Database Migrations:** Zero (`0`)

---

## 1. Final Residual Corrections (`P754-F04-R01`, `P754-F06-R01`, `P754-F07`)

### 1.1 `P754-F04-R01` — Historical Freight Provenance & Estimated Reevaluation

- **Historical Agreement Resolution Without Excluding Superseded Contracts:** `TransportationIntelligenceService.GetTransportationFreightSummaryAsync` and `ResolveContractedExpectedFreight` now query all non-deleted `CarrierRateAgreements` whose historical effective window overlaps the reporting period (`!a.IsDeleted && a.EffectiveFromUtc <= effectiveAsOf && (a.EffectiveToUtc == null || a.EffectiveToUtc >= start)`) without filtering `a.IsActive`. Valid historical agreement versions that were later superseded (`IsActive == false`) are resolved for shipments within their original effective window, while superseding agreements (`EffectiveFromUtc > effectiveTimestampUtc`) are never applied retroactively.
- **Original Persisted Quotation Preservation:** Persisted `CarrierCostStatus.Estimated` records remain immutable and are classified as `ExpectedChargeBasis = "AuthoritativeQuote"`, unaffected by subsequent agreement supersession or later carrier invoice weights.
- **Explicit Separation of Authoritative vs. Estimated Reevaluation vs. Unavailable:**
  - **`AuthoritativeQuote`**: Original persisted quote (`CarrierCostStatus.Estimated`) with active `CurrencyMaster` currency.
  - **`AuthoritativeHistoricalContract`**: Historical effective agreement (`FlatFee`/`SHIPMENT`, or `PerUnit` rated from authoritative shipment/package dispatch weight/pieces via `CarrierRateAgreement.CalculateRating(...)`). Later invoice `BilledWeightKg` never overwrites original shipment weight when original shipment weight exists.
  - **`EstimatedReevaluation`**: When no persisted quote and no original shipment weight exist, and only subsequent invoice `BilledWeightKg` is available, the rated amount is populated exclusively in `EstimatedReevaluatedCharge` / `EstimatedReevaluatedCurrency` and `ReconstructedEstimatedFreightCost` — **never** folded into authoritative `ExpectedCharge`, `ExpectedFreightCost`, or authoritative `FreightVariance`.
  - **`Unavailable`**: Missing quote and missing/incomplete rating inputs (`ExpectedCharge = null`, `EstimatedReevaluatedCharge = null`).
- **Authoritative vs. Estimated Variance Semantics:** `VarianceAmount` and `FreightVariance` strictly compare `ActualCharge` against authoritative `ExpectedCharge` in matching currency. `EstimatedVarianceAmount` and `EstimatedFreightVariance` track reconstructed reevaluation differences separately.
- **Frontend Presentation:** Updated `transportationIntelligenceApi.ts` and `FreightCostsReconciliationTab.tsx` to display `ExpectedChargeBasis`, separate `Reconstructed (Estimated)` and `Est. Variance (Reevaluated)` lines in currency partition cards, distinct `Est. CUR X.XX (Reevaluated)` cells in the reconciliation ledger, and updated methodology disclosures.

### 1.2 `P754-F06-R01` — Cross-Date Recalculation & Live-Projection Concurrency

- **Independent Dispatch-Date, Delivery-Date, and Exception-Date Populations:** `TransportationIntelligenceService.RecalculateTransportationAnalyticsAsync` now queries:
  1. `dispatchedCompliance`: `CarrierSlaComplianceRecords` where `FacilityId == facilityId && DispatchedAtUtc >= start && DispatchedAtUtc < endExclusive` — rebuilding dispatch counts strictly on `DispatchedAtUtc.Date`.
  2. `deliveredCompliance`: `CarrierSlaComplianceRecords` where `FacilityId == facilityId && DeliveredAtUtc != null && DeliveredAtUtc >= start && DeliveredAtUtc < endExclusive` — rebuilding delivery counts, on-time/late/unknown-SLA outcomes, first-attempt eligible/success counts, transit sums, and `LaneTransitSummaries` strictly on `DeliveredAtUtc.Date` **independently of when dispatch occurred** (so a shipment dispatched on Day 1 and delivered on Day 2 is preserved when recalculating Day 2 alone, Day 1 alone, Day 1+2 combined, or in reverse order).
  3. `exceptionsInWindow`: `ShipmentDeliveryExceptions` where `FacilityId == facilityId && OccurredAtUtc >= start && OccurredAtUtc < endExclusive` — attributing exceptions strictly to their authoritative `OccurredAtUtc.Date` without duplicating compliance-row exception counters. Where a historical compliance record has `QualifyingExceptionsCount > 0` without detailed `ShipmentDeliveryException` rows, `UnattributedHistoricalExceptionsCount` is reported explicitly rather than fabricating occurrence dates on `DispatchedAtUtc`.
- **Shared Facility Advisory Lock with Live Projections:** `TransportationProjectionService` (`ProcessShipmentDispatchedAsync`, `ProcessShipmentDeliveredAsync`, `ProcessDeliveryExceptionRecordedAsync`) now shares the exact same facility-scoped PostgreSQL advisory transaction lock (`pg_advisory_xact_lock(hashtextextended('transport_recalc:' || facilityId, 0::bigint))`) via `ExecuteUnderFacilityProjectionLockAsync` with `RecalculateTransportationAnalyticsAsync`, serializing concurrent live projection updates and facility-scoped recalculations without lost or duplicated counts while keeping other facilities isolated and global `ProjectionCheckpoints` / `AnalyticsEventDeduplicationRecords` untouched.
- **Truthful Reporting:** `TransportationRecalculationResultDto` reports `ComplianceRecordsProcessed`, `DispatchedRecordsProcessed`, `DeliveredRecordsProcessed`, `ExceptionsAttributed`, `UnattributedHistoricalExceptionsCount`, `DailyPerformanceRecordsRebuilt`, `LaneSummariesRebuilt`, and `CostRecordsEvaluated`.

### 1.3 `P754-F07` — Targeted Residual Verification

- **Exact Statistically Eligible Transit Percentiles (`n = 31 >= 30`):** `phase754-live-transportation-intelligence.spec.ts` asserts exact linear-interpolated percentile values (`sampleSize = 31`, `isStatisticallyReliable = true`, `P50 = 15.00`, `P75 = 22.50`, `P90 = 27.00`, `P95 = 28.50`) via both the live backend API and the rendered UI percentile table view, alongside the `< 30` insufficient-sample disclosure on `NPLEXP`.
- **Historical Provenance & Cross-Date Recalculation Verification:** Verified `AuthoritativeQuote` vs `Unavailable` reconciliation rows in the live browser, persisted cross-date `daily_carrier_performance_records` and `lane_transit_summaries` in PostgreSQL after live UI recalculation, Facility B sentinel isolation, `TransportationView` read-only `403`, live DB permission revocation, Client/Driver denial, and 4-viewport responsiveness.

---

## 2. Prior Consolidated Remediation Preserved (`P754-F01`–`P754-F07`)

All previously verified corrections from `275e36828828601900a80501bf1ca4142ec3ebd4` remain intact:
- **`P754-F01`**: Authoritative `FacilityCalendar` enforcement for `BusinessDays` (`requireAuthoritativeCalendar: true`), explicit `"UTC"` vs absent timezone distinction, `CalendarDays` without requiring a business calendar, fail-closed `MISSING_BUSINESS_CALENDAR` / `MISSING_TIMEZONE`.
- **`P754-F02`**: Nullable unknown SLA & first-attempt semantics, negative transit rejection (`null`), exact overview vs. carrier scorecard parity.
- **`P754-F03` & `P754-F05`**: Independent per-component native currency partitions, explicit `0.00` vs. unavailable `null`, physical shipment count vs. `MonetaryComponentCount`, fail-closed `CurrencyMaster` with zero empty-master bypasses.
- **`P754-F06`**: Dedicated `Permissions.Analytics.TransportationManage` mutation permission, rejection of unsupported client-scoped recalculation (`400`), immutable dispatch-time SLA snapshots, Facility B isolation, global checkpoint preservation.

---

## 3. Verification Matrix

| Suite | Result | Job / Evidence |
| :--- | :--- | :--- |
| **GitHub Actions — `.NET Unit & Security Regression Tests`** | **PASS** (`1,705 / 1,705`) | Workflow **#520**, Run `49133337727`, Job `151141347061` (`success`) — includes `P754_F04_R01_*` and `P754_F06_R01_*` |
| **GitHub Actions — `rollback-retry` (PostgreSQL 16 + Redis 7)** | **PASS** (`PG-1`–`PG-139.9`) | Workflow **#520**, Run `49133337727`, Job `151141346707` (`success`) — `PG-139.8` (historical superseded agreement + estimated reevaluation separation) & `PG-139.9` (cross-date Day1→Day2 recalculation + concurrent live `ProcessShipmentDeliveredAsync` serialization) |
| **GitHub Actions — `MDM-2.6 Live Backend Playwright E2E`** | **PASS** (`18 / 18`) | Workflow **#520**, Run `49133337727`, Job `151141346924` (`success`) — exact `P50=15.00 / P75=22.50 / P90=27.00 / P95=28.50` assertions, `AuthoritativeQuote` vs `Unavailable` rows, live UI recalculation DB verification, Facility B isolation, RBAC & 4 viewports |
| **Local Frontend Vitest & Production Build** | **PASS** (`23 / 23` files, `166 / 166` tests) | `npx tsc --noEmit`, `npx vitest run`, `npm run build` (`vite build`) all succeeded cleanly |

---

## 4. Remaining Limitations & Repository Preservation

- **Historical Exception Date Provenance:** Legacy compliance rows carrying `QualifyingExceptionsCount > 0` without corresponding `ShipmentDeliveryException` rows cannot have an occurrence date fabricated; they are disclosed via `UnattributedHistoricalExceptionsCount`.
- **Display Comparison Tolerance:** `DisplayComparisonTolerance = 0.01m` remains an analytical display indicator only and does not override authoritative billing or carrier invoice reconciliation tolerances.
- **Repository & Boundary Compliance:**
  - `main` and `origin/main` remain strictly unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`.
  - User-owned local/untracked artifacts (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) remain untouched and uncommitted.
  - External production connector gates (D2/D5) remain disabled; analytical reconciliation never mutates billing invoices or financial ledgers.
  - Phase 7.5.5 and Phase 8 have **not** been started. Execution stops here at the **Phase 7.5.4 Final Residual Acceptance Gate**.
