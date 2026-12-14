# Phase 7.5.5 — Consolidated Profitability & Cost-to-Serve Acceptance Remediation Report (P755-F01–F07)

**Status:** **PENDING INDEPENDENT ACCEPTANCE GATE**  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Baseline:** Implementation `2ae25dd38263add3df010947f84c64b9b95b047b` / Docs `a3ed62c83634c2d932b6e5f4cbebbb4a9d275f3f`  
**CI-Verified Remediation Implementation SHA:** `ee4336f25883fe61f56278e52292ad7f82069b7c`  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Additive EF Core Migration:** `20261214062816_Phase755_CurrencyPartitionedProfitabilityProjection` (strictly additive new table `daily_client_profitability_partitions` + 2 indexes; zero destructive changes or historical backfills)

---

## 1. Verified GitHub Actions CI & Local Evidence

| Verification Suite | Run / Reference | Result | Evidence |
| --- | --- | --- | --- |
| **GitHub Actions CI Workflow `#530`** | Run `49237643325`, Attempt `1`, SHA `ee4336f25883fe61f56278e52292ad7f82069b7c` | **3 / 3 PASSED** | All required CI jobs succeeded on Attempt 1 |
| `.NET Unit & Security Regression Tests` | Job `151476264420` (and local `dotnet test`) | **PASSED** | **1,711 / 1,711** tests passed (`0` failed, `0` skipped) |
| `rollback-retry` (PostgreSQL 16 + Redis 7) | Job `151476264443` | **PASSED** | **PG-1 through PG-140** passed on real PostgreSQL 16 (including `Phase755_CurrencyPartitionedProfitabilityProjection` migration) |
| `MDM-2.6 Live Backend Playwright E2E` | Job `151476264079` | **PASSED** | **19 / 19** live scenarios passed (`phase755-live-profitability-intelligence.spec.ts` exact-value P755-F07 suite) |
| Local Frontend TypeScript (`tsc --noEmit`) | `src/UI/Nexus3PLFrontend` | **PASSED** | `0` errors |
| Local Frontend Vitest (`vitest run`) | `src/UI/Nexus3PLFrontend` | **PASSED** | **24 / 24** files, **171 / 171** tests passed |
| Local Frontend Production Build (`vite build`) | `src/UI/Nexus3PLFrontend` | **PASSED** | Clean production bundle |

---

## 2. Finding-by-Finding Resolution Summary (P755-F01–F07)

| Finding | Root Cause Resolved | Exact Corrected Source Paths |
| --- | --- | --- |
| **P755-F01 — Revenue & Credit-Note Reconciliation** | Deducted `CreditNote.TotalAmount` directly from tax-exclusive subtotal, clamped negative revenue to 0 in recalculation, and assigned no-line invoices to `Handling`. Implemented `ResolveCreditNoteTaxSplit` aligned with `CbmsQueueService.ResolveCreditNoteTaxBreakdown`: zero-tax invoices deduct full credit; full invoice reversals deduct `OriginalInvoice.SubtotalAmount` and separately track `OriginalInvoice.TaxAmount` reversal (`CreditNotesTaxReversed`); partial credits against taxable invoices without persisted tax breakdown are disclosed as `UnresolvedTaxCreditNotes` rather than fabricating historical tax splits. Excluded credit notes on Draft/Voided invoices, preserved negative net billed revenue everywhere, attributed credit notes via `CreditNoteLine.OriginalInvoiceLine.ChargeCategory` (fallback `UnattributedRevenueAdjustment`), and attributed no-line invoices to `UnattributedInvoiceRevenue`. | `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProfitabilityAnalyticsService.cs`, `src/Core/Warehouse3PL.Application/Common/Models/ProfitabilityAnalyticsModels.cs`, `src/UI/Nexus3PLFrontend/src/pages/analytics/Profitability/RevenueReconciliationCoverageTab.tsx` |
| **P755-F02 — Canonical Authoritative Cost-Source Integration** | Carrier costs blindly summed all non-`Estimated` records per shipment; workforce costs read `DailyWorkerProductivitySummaries` (dropping `MixedCurrencyPartitioned` worker-days), did not exclude `ScheduledBreak`, and treated arbitrary non-authoritative idle wages as valid estimates. Implemented `DeduplicateCarrierCostRecords` (`Reconciled` > `Disputed` > `Invoiced` > `ActualConfirmed` > `Estimated`, preserving independent additive packages/carrier-invoices, adding deduplicated `CarrierCostAdjustments`, and checking cross-period authoritative records before including `Estimated` quotes). Integrated Phase 7.5.3 workforce contract directly from `WorkerTaskExecutionLogs` (preserving `MixedCurrencyPartitioned` worker-days, falling back to summaries only for worker-days with zero task logs), excluded `LaborIdleTimeReason.ScheduledBreak`, and applied exact Phase 7.5.3 bounded ±12h `EstimatedWorkerNearestTask12h` (rejecting boundary-spanning and equal-distance conflicts as unpriced/ambiguous). | `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProfitabilityAnalyticsService.cs`, `tests/Warehouse3PL.UnitTests/Analytics/Phase755ProfitabilityAnalyticsTests.cs` |
| **P755-F03 — Policy-Authoritative Shared-Cost Allocation** | Pooled entire reporting window onto one representative date, summed incompatible UOMs, substituted `1m` for `Quantity <= 0`, fell back to invoice count, and hardcoded 2 decimal places. Implemented policy `SHARED_LABOR_ACTIVITY_COUNT_V2` (v2, effective `2025-01-01`) on strict **daily grain** `(FacilityId, DateUtc, CurrencyCode)` guaranteeing date-range invariance. Uses homogeneous UOM when all facility-day activities share one UOM, else `NormalizedBillableActivityCount` (never summing incompatible physical UOMs, never substituting `1` for `Quantity <= 0`, never falling back to invoice count). Validates `ClientFacilityAccess` ownership & historical revocation, preserves 100% as `UnallocatedAmount` when no valid driver exists, rounds at exact `CurrencyMaster.MinorUnits` precision (`0` for JPY, `2` for NPR/USD/EUR, `3` for KWD) with verified `ConservationResidual == 0`, and strips other clients' allocation lines from client-filtered responses. | `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProfitabilityAnalyticsService.cs`, `src/UI/Nexus3PLFrontend/src/pages/analytics/Profitability/CostToServeDriversTab.tsx` |
| **P755-F04 — Truthful Contribution & Valuation Completeness** | Classified incomplete partial operational contribution as `"Profitable"` and exposed `AuthoritativeContributionMarginPercent` despite unmodeled facility lease/depreciation overhead. Replaced with `"Partial Operational Contribution"`, `PartialPositiveContribution` / `PartialNegativeContribution` / `PartialBreakEven` / `Incomplete` classifications (`ProfitableClientSegmentsCount = 0` until full overhead GL exists), withheld complete `AuthoritativeContributionMarginPercent` (`null`) while exposing explicitly labeled `PartialContributionMarginPercent`, distinguished `NoData`, `MissingRevenue`, `ExplicitZeroRevenue`, `NegativeNetRevenue`, `IncompleteNoCostEvidence`, `PartialContribution`, and `EstimatedOnly`, and added positive evidence-presence flags (`HasRevenueEvidence`, `HasAuthoritativeCostEvidence`, `HasEstimatedCostEvidence`) across partitions, client rows, and daily trends. | `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProfitabilityAnalyticsService.cs`, `src/Core/Warehouse3PL.Application/Common/Models/ProfitabilityAnalyticsModels.cs`, `src/UI/Nexus3PLFrontend/src/pages/analytics/Profitability/ProfitabilityOverviewTab.tsx`, `src/UI/Nexus3PLFrontend/src/pages/analytics/Profitability/ClientServiceProfitabilityTab.tsx` |
| **P755-F05 — Unified Live & Persisted Profitability Calculation** | `RecalculateProfitabilityAsync` previously re-implemented conflicting logic, clamped negative revenue to 0, and dropped secondary currencies due to legacy unique index `(ClientId, FacilityId, DateUtc, TimeGrain)`. Added currency-partitioned entity `DailyClientProfitabilityPartition` (`daily_client_profitability_partitions`, unique on `(client_id, facility_id, date_utc, currency_code, allocation_policy_identity)`) via additive migration `20261214062816_Phase755_CurrencyPartitionedProfitabilityProjection`. Unified ALL live queries and `RecalculateProfitabilityAsync` onto the single `ComputeCanonicalLedgerAsync` engine, persisting every currency partition without clamping or dropping currencies while keeping backward-compatible `DailyClientProfitabilitySummaries` synchronized for legacy consumers (`ControlTower`, `ProfitabilityIntelligenceController`, `AnalyticsQueryService`). | `src/Core/Warehouse3PL.Domain/Entities/Analytics/DailyClientProfitabilityPartition.cs`, `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/DailyClientProfitabilityPartitionConfiguration.cs`, `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261214062816_Phase755_CurrencyPartitionedProfitabilityProjection.cs`, `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProfitabilityAnalyticsService.cs` |
| **P755-F06 — Historical Reporting, FX & Publication Integrity** | Exposed explicit `ReportingMode = "CurrentStatePeriodWithFxValuationAsOf"`, `FxValuationAsOfUtc`, and `HistoricalReportingLimitationNote` distinguishing current-state period evidence from effective-dated approved FX valuation. Coordinated manual facility recalculation and live `AnalyticsProjectionService.GetOrCreateClientSummariesAsync` writes via shared PostgreSQL facility advisory lock `pg_advisory_xact_lock(hashtextextended('profitability_proj:' || facilityId, 0::bigint))`. Preserved `ProfitabilityManage` authorization, client-scoped `400` rejection, future-date rejection, and zero mutation of billing/payment/stock records. | `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsProjectionService.cs`, `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProfitabilityAnalyticsService.cs`, `src/Core/Warehouse3PL.Application/Common/Models/ProfitabilityAnalyticsModels.cs` |
| **P755-F07 — Deterministic Browser & PostgreSQL Acceptance** | Replaced lower-bound and visibility-only E2E assertions with isolated Nepal (`NPR` + `EUR`) and US (`USD`) facilities and 2 isolated clients asserting exact revenue (`82,000 NPR`, `500 EUR`, `2,000 USD`), exact VAT exclusion (`13,000`), exact full credit-note tax reversal (`2,600`), exact unresolved partial taxable credit note (`5,650`), exact deduplicated carrier cost (`30,000` vs `28,000` `ActualConfirmed`), exact daily allocation (`10,000` allocated 5k/5k, `3,000` Day 2 unallocated, `Residual == 0`), exact bounded ±12h estimated idle (`2,000`, `ScheduledBreak` excluded), exact uninvoiced freight estimate (`4,000`), Approved FX & `FxUnavailable`, direct PostgreSQL `daily_client_profitability_partitions` parity (`82000.00|40000.00`), read-only Staff `403`, live DB permission revocation with the SAME JWT, Client `403` API + UI denial, Error/Retry recovery, synchronized delayed obsolete-response fencing via `analytics-window-filter`, and all 4 tabs across `1440×900`, `1024×768`, `768×1024`, and `375×812`. | `src/UI/Nexus3PLFrontend/e2e-live/phase755-live-profitability-intelligence.spec.ts`, `tests/verification/Phase73PostgresCheck/Phase755ProfitabilityAnalyticsPostgresCheck.cs`, `tests/Warehouse3PL.UnitTests/Analytics/Phase755ProfitabilityAnalyticsTests.cs` |

---

## 3. Changed Files & Migrations Inventory

- **Domain & Application:**
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/DailyClientProfitabilityPartition.cs` (new)
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IApplicationDbContext.cs`
  - `src/Core/Warehouse3PL.Application/Common/Models/ProfitabilityAnalyticsModels.cs`
- **Infrastructure & Additive Migration:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/ApplicationDbContext.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/DailyClientProfitabilityPartitionConfiguration.cs` (new)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261214062816_Phase755_CurrencyPartitionedProfitabilityProjection.cs` (new)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261214062816_Phase755_CurrencyPartitionedProfitabilityProjection.Designer.cs` (new)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/ApplicationDbContextModelSnapshot.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsProjectionService.cs`
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProfitabilityAnalyticsService.cs`
- **Frontend (`src/UI/Nexus3PLFrontend`):**
  - `src/services/profitabilityAnalyticsApi.ts`
  - `src/pages/analytics/Profitability/ProfitabilityOverviewTab.tsx`
  - `src/pages/analytics/Profitability/ClientServiceProfitabilityTab.tsx`
  - `src/pages/analytics/Profitability/CostToServeDriversTab.tsx`
  - `src/pages/analytics/Profitability/RevenueReconciliationCoverageTab.tsx`
- **Tests:**
  - `tests/Warehouse3PL.UnitTests/Analytics/Phase755ProfitabilityAnalyticsTests.cs`
  - `tests/verification/Phase73PostgresCheck/Phase755ProfitabilityAnalyticsPostgresCheck.cs`
  - `src/UI/Nexus3PLFrontend/e2e-live/phase755-live-profitability-intelligence.spec.ts`

---

## 4. Documented Limitations & Preserved Artifacts

- **Historical Reporting Mode:** `CurrentStatePeriodWithFxValuationAsOf` evaluates current authoritative financial records within `[StartDateUtc, EndDateUtc]` and applies `FxValuationAsOfUtc` strictly to effective-dated `VerifiedApproved` FX conversion; full point-in-time historical accounting-state reconstruction is not implemented and is explicitly disclosed in `HistoricalReportingLimitationNote`.
- **Unmodeled Overhead:** Facility lease/rent, utilities, and capital equipment depreciation are not yet captured in a GL cost ledger; therefore, all operational contribution metrics are explicitly labeled **Partial Operational Contribution** and `ProfitableClientSegmentsCount` remains `0` until full overhead modeling is introduced.
- **Partial Credit Notes on Taxable Invoices:** Because `CreditNote` does not persist separate `SubtotalAmount` / `TaxAmount` fields, partial credit notes against taxable invoices are disclosed as `UnresolvedTaxCreditNotes` rather than fabricating historical tax splits.
- **User-Owned Artifact Preservation:** `src/Presentation/Warehouse3PL.WebApi/Controllers/ProfitabilityIntelligenceController.cs`, `Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `docs/Phase6_7_8_Discovery.md`, and `mapnav/` remain completely untouched, unstaged, and uncommitted. `main` and `origin/main` remain at `a198f02090194ce4d59dec2941c89d519757f4b4`.

---

## 5. Gate Status

All consolidated findings (`P755-F01` through `P755-F07`) are resolved and verified **3/3 GREEN** in CI Workflow `#530` (Run `49237643325`, Attempt `1`, SHA `ee4336f25883fe61f56278e52292ad7f82069b7c`). Execution is **STOPPED** at the **Phase 7.5.5 Independent Acceptance Gate**. Phase 7.5.6 and Phase 8 have not been started.
