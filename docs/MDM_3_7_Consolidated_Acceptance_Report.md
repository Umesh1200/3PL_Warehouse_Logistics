# MDM-3.7 — MDM-3 Consolidated Acceptance Gate Report

**Branch:** `feature/phase-7-enterprise-frontend`  
**Implementation Commit:** `eaa50ff232dfb2aa3f10665b510bdeb20173f429` (`eaa50ff`)  
**Accepted Backend Baseline:** `31514cf6fb94118bf43f446a60c816dc44f102ba`  
**Verified CI Run:** [Run #367 (`47639617887`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47639617887) — `WORKFLOW_RUN_CONCLUSION_SUCCESS` (`3/3` jobs passed)

---

## 1. Consolidated Scope & Resolved Findings

1. **Ambiguity-Lock & Payment-Idempotency Persistence Across Unmounts, Scope Changes & Navigation:**
   - Updated [`useSingleFlight`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/components/billing/BillingShared.tsx) in `BillingShared.tsx` to persist `ambiguousLock` in `sessionStorage` (with in-memory fallback) keyed by `(lockNamespace, clientId, facilityId)`, with isolated namespaces (`periods-runs`, `invoices-disputes`, `payments-ar`, `cbms-queue`, `rate-cards`).
   - Updated [`PaymentsAndArPanel.tsx`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/components/billing/PaymentsAndArPanel.tsx) to persist `pendingPayKey` per `clientId` in `sessionStorage`, preserving the exact idempotency key across modal close/reopen, tab unmounting/remounting, scope switching `A -> B -> A`, and route navigation until `paymentsApi.record(...)` succeeds.
   - Confirmed `ambiguousLock` is cleared only upon a successful authoritative refresh (`clearAmbiguousOnAuthoritativeRefresh`) or mutation completion, never on failed refresh or scope switch.

2. **Immutable Financial Confirmation Context Binding:**
   - Fixed the stale-render defect in [`ConfirmActionModal`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/components/billing/BillingShared.tsx) where `isContextDrifted` was computed during render before `useEffect` updated `openedKeyRef.current`.
   - `ConfirmActionModal` now captures `openedKeyRef.current` and `openedDescriptorRef.current` strictly on the `false -> true` `isOpen` transition, never recapturing on mid-open changes to `title`, `subtitle`, `confirmLabel`, or `boundContextKey`, and validates `latestBoundKeyRef.current` and `latestDescriptorRef.current` directly inside `handleSubmit`.

3. **Cross-Country Nepal (`NP`) & US (`US`) Commercial, Tax, Invoicing, Payment & CBMS Verification:**
   - **US (`FAC-ORD1` / `USD` / zero-tax fixture):** Verified full UI workflow in [`mdm36-live-billing.spec.ts`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/e2e-live/mdm36-live-billing.spec.ts): RateCard (`USD`) -> Schedule -> `InboundReceiving` (`1`) / `PALLET` / `250` -> `/api/v1/rate-cards/effective-rate` -> Batch Rating (`1` rated, `0` missing, `500` total) -> Dry-Run Preview -> Committed Run -> Invoice Approve & Issue -> Credit Note Draft & Issue (`50` `Issued`) -> Payment Record (`200` `USD`) & Allocate -> Customer Statement (`500` invoiced, `200` paid, `300` outstanding) -> persisted backend invoice (`PartiallyPaid = 5`, `totalAmount: 500`, `paidAmount: 200`, `outstandingBalance: 300`) -> tablet (`768x1024`) & mobile (`375x812`) modal -> `/app/admin/tax-jurisdictions` (`Tax Jurisdictions`, `level: 4`) -> Client Portal RBAC (`403 Forbidden` on admin route, Staff-only tab hidden on `/app/billing`).
   - **Nepal (`NP` / `NPR` / `13% VAT` / `isCbmsMandated = true`):** Verified Nepal facility + CBMS-mandated `LegalEntity` + isolated `TaxJurisdiction` + `13% VAT` `TaxRateRule` -> `NPR` client -> RateCard defaulting to `#new-rc-curr = NPR` -> `InboundReceiving` (`1`) / `PALLET` / `1000` -> Batch Rating (`2000` `NPR`) -> Committed Run -> Invoice Approve & Issue (`subtotalAmount: 2000`, `taxAmount: 260`, `totalAmount: 2260`, `currency: NPR`) -> CBMS Readiness & Queue (`Tax Resolved` badge, active mandatory `Cancel Entry` suppressed, `Mark ReadyForDispatch` transitioning to `ReadyForDispatch` within the MDM-3.5 pre-connector boundary).

---

## 2. Automated Verification Evidence

| Check | Result | Scope / Notes |
| :--- | :--- | :--- |
| **Frontend Production Build** (`npm run build`: `tsc --noEmit && vite build`) | **Passed** (`0` errors, `12.66s`) | Executed on final implementation state `eaa50ff`. |
| **Frontend Vitest** (`npx vitest run --maxWorkers=1`) | **15/15 files, 131/131 tests passed** (`88.45s`) | Includes 9 tests in [`billing-tax-workbench.test.tsx`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/test/billing-tax-workbench.test.tsx) covering ambiguity-lock & idempotency persistence across unmount/scope switch `A -> B -> A` and all 4 `ConfirmActionModal` lifecycle cases. |
| **GitHub Actions CI — `.NET Unit & Security Regression Tests`** | **Success** | [Run #367 (`47639617887`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47639617887) (`1,565` unit/security tests; backend unchanged since accepted `31514cf6`). |
| **GitHub Actions CI — `rollback-retry` (`PG-1`–`PG-127`)** | **Success** | [Run #367 (`47639617887`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47639617887) on PostgreSQL 16 + Redis 7. |
| **GitHub Actions CI — `MDM-2.6 Live Backend Playwright E2E`** | **Success** | [Run #367 (`47639617887`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47639617887): `mdm26-live-admin.spec.ts`, `mdm27-live-ops.spec.ts`, and both US & Nepal tests in `mdm36-live-billing.spec.ts`. |

---

## 3. Documented Limitations & Repository State

- **External CBMS Dispatch Boundary Preserved:** External IRD/CBMS submission and acknowledgement states remain deferred to **MDM-5.2**; UI and live tests stop at internal `ReadyForDispatch`.
- **Local PostgreSQL/Redis Limitation:** PostgreSQL, Redis, Docker, and WSL are not installed on this Windows host; live-backend Playwright E2E and `PG-1`–`PG-127` verification were executed in GitHub Actions CI (`ubuntu-latest` + `postgres:16-alpine` + `redis:7-alpine`).
- **`main` & `origin/main`:** Unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- **Preserved untracked artifacts:** `docs/Phase6_7_8_Discovery.md` and `mapnav/`.
- **Next Stage:** `MDM-4.1` (not started; stopped at MDM-3.7 acceptance gate).
