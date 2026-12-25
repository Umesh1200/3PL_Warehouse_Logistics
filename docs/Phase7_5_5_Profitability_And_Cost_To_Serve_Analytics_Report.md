# Phase 7.5.5 — Profitability & Cost-to-Serve Analytics Implementation & Verification Report

**Status:** **PENDING INDEPENDENT ACCEPTANCE GATE**  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Phase 7.5.4 Baseline:** `c0993c6689ece4f88868ca2ed823c3640b2c98c2` (Docs HEAD `e41a700016150c61489a00b8842376eca1062602`, formally closed in `docs/Phase7_5_4_Consolidated_Transportation_And_Carrier_Analytics_Acceptance_Remediation_Report.md`)  
**Phase 7.5.5 CI-Verified Implementation SHA:** `2ae25dd38263add3df010947f84c64b9b95b047b`  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**New EF Core Migrations:** `0` (zero schema changes required; all authoritative billing, carrier cost, workforce, currency, and FX tables already exist)

---

## 1. Verified GitHub Actions CI & Local Evidence

| Verification Suite | Run / Reference | Result | Evidence |
| --- | --- | --- | --- |
| **GitHub Actions CI Workflow `#523`** | Run `49221777640`, Attempt `1`, SHA `2ae25dd38263add3df010947f84c64b9b95b047b` | **3 / 3 PASSED** | All required CI jobs succeeded on first attempt |
| `.NET Unit & Security Regression Tests` | Job `151424813635` (and local `dotnet test`) | **PASSED** | **1,710 / 1,710** tests passed (`0` failed, `0` skipped) |
| `rollback-retry` (PostgreSQL 16 + Redis 7) | Job `151424814121` | **PASSED** | **PG-1 through PG-140** passed on real PostgreSQL 16 |
| `MDM-2.6 Live Backend Playwright E2E` | Job `151424813916` | **PASSED** | **19 / 19** live browser scenarios passed (including `phase755-live-profitability-intelligence.spec.ts`) |
| Local Frontend TypeScript (`tsc --noEmit`) | `src/UI/Nexus3PLFrontend` | **PASSED** | `0` errors |
| Local Frontend Vitest (`vitest run`) | `src/UI/Nexus3PLFrontend` | **PASSED** | **24 / 24** files, **171 / 171** tests passed |
| Local Frontend Production Build (`vite build`) | `src/UI/Nexus3PLFrontend` | **PASSED** | Clean production bundle generated |

---

## 2. Architecture, Accounting Integrity & Provenance Controls

### 2.1 User-Owned Artifact Preservation
- `src/Presentation/Warehouse3PL.WebApi/Controllers/ProfitabilityIntelligenceController.cs` (owning `GET /api/v1/analytics/profitability/contributions` and `GET /api/v1/analytics/profitability/shipments/{shipmentId:guid}`) was preserved completely untouched.
- A non-conflicting controller `ProfitabilityAnalyticsController.cs` was added under `[Route("api/v1/analytics/profitability")]` exposing:
  - `GET /api/v1/analytics/profitability/overview`
  - `GET /api/v1/analytics/profitability/clients`
  - `GET /api/v1/analytics/profitability/cost-to-serve`
  - `GET /api/v1/analytics/profitability/reconciliation`
  - `POST /api/v1/analytics/profitability/recalculate`

### 2.2 Accounting Semantics & Anti-Double-Counting
- **Metric Terminology:** Explicitly labeled **Operational Contribution** (`NetBilledOperatingRevenue_TaxExcluded` minus authoritative direct and allocated operating costs), never mislabeled as audited Gross, Operating, or Net Profit.
- **Tax-Excluded Net Billed Operating Revenue:** Computed from Issued/Approved/Paid/PartiallyPaid/Disputed `Invoice.SubtotalAmount` (strictly excluding `Invoice.TaxAmount` VAT/sales tax, `Draft` invoices, and `Voided` invoices) minus Issued/Applied `CreditNote.TotalAmount`.
- **Anti-Double-Counting:**
  - `BillableActivities` with `InvoiceId != null` or `Status == Invoiced` are excluded from `UnbilledRatedActivityRevenue` and counted separately in `InvoicedActivityExcludedFromUnbilledCount`.
  - Customer payments received (`PaidAmount`) are tracked as AR settlement (`PaymentsReceivedNotNewRevenue`) and never counted as new revenue.
  - Buy-side `CarrierCostRecords` with `Status == Estimated` are excluded whenever an authoritative record (`ActualConfirmed`, `Invoiced`, `Reconciled`, `Disputed`) exists for the same `ShipmentId`; uninvoiced estimated quotes are tracked strictly in `SeparatelyTrackedEstimatedCost`.
  - Non-authoritative estimated idle labor costs are separated from authoritative idle costs and never folded into `AuthoritativeContribution`.
  - Unmodeled cost pools (`Facility Overhead / Lease & Utilities`, `Equipment Depreciation & Capital Overhead`) and excluded non-operating items (`Inventory Asset Value`, `Advisory Slotting Savings`, `Collected VAT / Sales Tax`, `Customer Payments Received`) are explicitly disclosed rather than fabricated as `0.00`.

### 2.3 Shared-Cost Allocation Conservation & Multi-Country FX
- **Exact Conservation (`ProfitabilityAnalyticsService.AllocateWithConservation`):** Authoritative facility workforce labor and authoritative idle labor pools are allocated across active facility clients using deterministic activity-volume weights with largest-remainder cent rounding (`TotalAllocatedAmount + UnallocatedAmount == TotalPoolAmount`, `ConservationResidual == 0.00m`, `IsConservationVerified == true`).
- **Fail-Closed Currency Validation & Native Partitions:** All monetary inputs are validated against active `CurrencyMaster` records (no empty-master bypass). Multi-country results (`NPR`, `USD`, `EUR`, and any additional active ISO currency) are partitioned natively and never summed or ranked raw across denominations.
- **Optional Approved FX Conversion:** Reporting-currency conversion uses `WorkforceScheduleContextResolver.TryResolveApprovedFxRateAsync` (effective-dated `VerifiedApproved` FX rates only). Missing FX rates report `FxUnavailable` with `null` converted totals.
- **Valuation Completeness & Safe Margins:** Missing cost evidence produces `IncompleteNoCostEvidence` (never implying a 100% profit margin); zero/negative revenue produces `ZeroRevenue` with `null` margin percentage (no division by zero).

### 2.4 Confidentiality RBAC & Facility-Scoped Transactional Recalculation
- **Internal 3PL Confidentiality Boundary:** All five `ProfitabilityAnalyticsController` endpoints enforce `allowClient: false` via DB-authoritative `TransportationAnalyticsAuthorization`. Both `Client` and `Driver` principals receive HTTP `403 Forbidden` (and immediate frontend denial with zero API calls).
- **Read/Write Separation:** Read endpoints require `Permissions.Analytics.ProfitabilityView`; `POST /recalculate` requires dedicated `Permissions.Analytics.ProfitabilityManage` and rejects client-scoped recalculation requests with HTTP `400 BadRequest` and future UTC dates with `ValidationException`.
- **PostgreSQL Advisory-Locked Recalculation:** `RecalculateProfitabilityAsync` runs inside a PostgreSQL execution-strategy transaction serialized by `pg_advisory_xact_lock(hashtextextended('profitability_recalc:' || facilityId, 0::bigint))`, deterministically rebuilding `DailyClientProfitabilitySummaries` strictly for `facilityId` without affecting other facilities or mutating commercial billing/ledger records.

---

## 3. Integrated Frontend Deliverables (`src/UI/Nexus3PLFrontend`)

- **Route & Navigation:** `/app/analytics/profitability` registered in `src/App.tsx` and linked under **Intelligence & Oversight** in `src/components/layout/Sidebar.tsx` (Staff-only, gated on `analytics:profitability:view`, hidden from Client and Driver).
- **Modules:**
  - `src/services/profitabilityAnalyticsApi.ts`
  - `src/pages/analytics/Profitability/ProfitabilityIntelligencePage.tsx`
  - `src/pages/analytics/Profitability/ProfitabilityOverviewTab.tsx`
  - `src/pages/analytics/Profitability/ClientServiceProfitabilityTab.tsx`
  - `src/pages/analytics/Profitability/CostToServeDriversTab.tsx`
  - `src/pages/analytics/Profitability/RevenueReconciliationCoverageTab.tsx`
- **UI Patterns:** Reuses `AppShell`, `AnalyticsFilterBar`, `AnalyticsKpiCard`, `FreshnessBadge`, `HorizontalBarChart`, `AnalyticsMethodologyNotice`, `PermissionGuard`, scope-keyed remounting, `AbortController` obsolete-response fencing, error/Retry recovery, and responsive layouts verified across `1440×900`, `1024×768`, `768×1024`, and `375×812`.

---

## 4. Regression Coverage Inventory

1. **`.NET` Unit Tests (`tests/Warehouse3PL.UnitTests/Analytics/Phase755ProfitabilityAnalyticsTests.cs`):** 5 tests covering tax-excluded revenue, credit notes, Draft/Void exclusion, AR/payment separation, anti-double-counting, shared-cost allocation conservation (0.00 penny drift), authoritative vs estimated labor/freight, incomplete/zero-revenue null margins, multi-country NP/US/DE partitions, Approved FX / `FxUnavailable`, empty `CurrencyMaster` fail-closed, deterministic recalculation, Facility B isolation, and future-date rejection.
2. **PostgreSQL 16 Verification (`tests/verification/Phase73PostgresCheck/Phase755ProfitabilityAnalyticsPostgresCheck.cs`, `PG-140`):** Real PostgreSQL 16 TestServer verification of multi-currency accounting, Client `403`, Driver `403`, read-only Staff `403` on recalculate, client-scoped `400` on recalculate, concurrent `pg_advisory_xact_lock` recalculation with Facility B isolation, and live DB permission revocation.
3. **Frontend Vitest (`src/UI/Nexus3PLFrontend/src/test/profitability-intelligence.test.tsx`):** 5 tests covering Client/Driver confidentiality denial with zero API calls, multi-currency partitions, `analytics:profitability:manage` button gating, and Error/Retry recovery.
4. **Live Backend Playwright E2E (`src/UI/Nexus3PLFrontend/e2e-live/phase755-live-profitability-intelligence.spec.ts`):** End-to-end live PostgreSQL + ASP.NET Core + Vite browser workflow covering API RBAC confidentiality (`403` for Client), Approved FX conversion, all 4 tabs, verified shared-cost conservation badge, live recalculation, 4 responsive viewports, and Client UI confidentiality denial.

---

## 5. Gate Status

Phase 7.5.5 implementation, tests, and 3/3 GREEN CI verification are complete. Execution is **STOPPED** at the **Phase 7.5.5 Independent Acceptance Gate**. Phase 7.5.6 and Phase 8 have not been started.
