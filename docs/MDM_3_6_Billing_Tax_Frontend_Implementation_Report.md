# MDM-3.6 — Billing & Tax Frontend Implementation Report

**Branch:** `feature/phase-7-enterprise-frontend`  
**Implementation Commit:** `10d77dc5037fa6727517a9f14ae598792f8423cd` (`10d77dc`)  
**Accepted Backend Baseline:** `31514cf6fb94118bf43f446a60c816dc44f102ba` (MDM-3.5 docs: `b1192c3d1292f91846f423d396c8cd82d7e7421e`)  
**Verified CI Run:** [Run #363 (`47626414153`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47626414153) — `WORKFLOW_RUN_CONCLUSION_SUCCESS` (`3/3` jobs passed)

---

## 1. Implemented Pages & Routes

| Route | Component | Purpose |
| :--- | :--- | :--- |
| `/app/billing` | [`BillingWorkbenchPage.tsx`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/pages/billing/BillingWorkbenchPage.tsx) | Commercial workbench hosting Invoices/Credit Notes/Disputes, Rate Cards & Schedules, Billing Periods & Runs, Payments & AR, CBMS Readiness & Queue, and Tax & Financial Masters. |
| `/app/admin/tax-jurisdictions` | [`TaxMasterAdminPage.tsx`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/pages/admin/TaxMasterAdminPage.tsx) | Staff administration for Tax Jurisdictions (`TaxJurisdictionsController`). |
| `/app/admin/tax-rate-rules` | [`TaxMasterAdminPage.tsx`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/pages/admin/TaxMasterAdminPage.tsx) | Staff administration for Tax Rate Rules (`TaxRateRulesController`). |
| `/app/admin/client-tax-profiles` | [`TaxMasterAdminPage.tsx`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/pages/admin/TaxMasterAdminPage.tsx) | Client Tax Profile administration / client read-only inspection (`ClientTaxProfilesController`). |
| `/app/admin/legal-entities` *(existing)* | `MetadataAdminPage` (`LegalEntity`) | Preserved & linked from Tax & Financial Masters (no duplicate route). |
| `/app/admin/fx-rates` *(existing)* | `MetadataAdminPage` (`FxRate`) | Preserved & linked from Tax & Financial Masters (no duplicate route). |

---

## 2. Endpoint-to-Screen Coverage Matrix

| Backend Controller & Endpoints | Frontend Service | Workbench Screen / Panel |
| :--- | :--- | :--- |
| `LegalEntitiesController` (`/api/v1/legal-entities`) | `taxMastersApi.listLegalEntities` + `DynamicEntityPage` | `/app/admin/legal-entities`, `BillingPeriodsAndRunsPanel`, `TaxMastersPanel` |
| `FxRatesController` (`/api/v1/fx-rates`, `/convert`) | `taxMastersApi.convertFx` + `DynamicEntityPage` | `/app/admin/fx-rates`, `TaxMastersPanel` (FX Conversion Lookup) |
| `TaxJurisdictionsController` (`/api/v1/tax-jurisdictions`, `/{id}/status`) | `taxMastersApi.*TaxJurisdiction*` | `/app/admin/tax-jurisdictions`, `TaxMastersPanel` |
| `TaxRateRulesController` (`/api/v1/tax-rate-rules`, `/{id}/status`) | `taxMastersApi.*TaxRateRule*` | `/app/admin/tax-rate-rules`, `TaxMastersPanel` |
| `ClientTaxProfilesController` (`/api/v1/client-tax-profiles`, `/{id}/status`) | `taxMastersApi.*ClientTaxProfile*` | `/app/admin/client-tax-profiles`, `TaxMastersPanel` |
| `RateCardsController` (`/api/v1/rate-cards`, `/activate`, `/supercede`, `/archive`, `/schedules`, `/lines`, `/effective-schedule`, `/effective-rate`) | `rateCardsApi.*` | `RateCardsPanel` |
| `BillingController` (`/api/v1/billing/periods`, `/lock`, `/reopen`, `/close`, `/reconcile-spend`, `/activities`, `/unrated`, `/rate`, `/rate-batch`, `/storage/snapshots/{id}/rate`, `/runs/preview`, `/runs`) | `billingApi.*` | `BillingPeriodsAndRunsPanel` |
| `InvoicesController` (`/api/v1/invoices`, `/approve`, `/issue`, `/void`, `/credit-notes`, `/disputes`) | `invoicesApi.*` | `InvoicesAndDisputesPanel` |
| `PaymentsController` (`/api/v1/payments`, `/allocate`, `/reverse`, `/statements`) | `paymentsApi.*` | `PaymentsAndArPanel` |
| `CbmsQueueController` (`/api/v1/cbms/readiness/...`, `/queue`, `/ready`, `/hold`, `/cancel`, `/recover`, `/reconcile/...`) | `cbmsApi.*` | `CbmsQueuePanel` |

---

## 3. Permission-to-Action Matrix

| Action / Route | Required Permission(s) | UserType Scope |
| :--- | :--- | :--- |
| View `/app/billing` | `billing:view`, `billing:manage-rates`, or `billing:generate-invoices` | `Staff`, `Client` (Drivers blocked `403`) |
| Tax Jurisdictions & Tax Rate Rules CRUD/Status | `global:compliance:manage` or `billing:manage-rates` | `Staff` only |
| Client Tax Profiles CRUD/Status | `billing:manage-rates`, `clients:edit`, or `global:compliance:manage` | `Staff` only (`Client` read-only if permitted) |
| Rate Card & Schedule Create/Lifecycle/Lines | `billing:manage-rates` | `Staff` only |
| Billing Period Lifecycle, Activity Rating, Preview & Committed Runs | `billing:generate-invoices` | `Staff` only (client-wide committed runs blocked for facility-scoped non-SuperAdmin Staff) |
| Invoice Approve/Issue/Void, Credit Notes, Disputes | `billing:generate-invoices` | `Staff` only |
| Payment Record/Allocate/Reverse | `billing:generate-invoices` | `Staff` only |
| CBMS Ready / Hold / Cancel / Recover / Reconcile | `billing:generate-invoices` | `Staff` only |

---

## 4. Architecture, Scope & Sequence Diagrams

### Frontend Component & API Architecture
- **Typed Contracts & Formatters:** [`billing.ts`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/types/billing.ts), [`billingFormatters.ts`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/utils/billingFormatters.ts) (`formatNullableMoney` preserves `null` as `"Unresolved"` and genuine `0` as `0.00`).
- **API Client:** [`billingApi.ts`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/services/billingApi.ts) wraps `apiClient` with `AbortSignal` propagation.
- **Single-Flight & Scope Guards:** [`BillingShared.tsx`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/components/billing/BillingShared.tsx) provides `useSingleFlight(scopeGeneration)`, `BillingStatusBadge`, `BillingAlert`, and `ConfirmActionModal`.

### Billing Workflow Diagram

```mermaid
flowchart LR
    RC["Rate Cards & Schedules"] --> Act["Billable Activities (PendingRating)"]
    Act -- "Rate / Rate Batch / Storage" --> Rated["Rated Activities"]
    Rated --> Prev["Dry-Run Preview (Invalidated on Param/Scope Change)"]
    Prev -- "Explicit Confirmation" --> Run["Committed Billing Run"]
    Run --> Inv["Draft Invoice (Locked Snapshot)"]
    Inv -- "Approve & Issue" --> Issued["Issued Invoice"]
    Issued -- "If CBMS Mandated" --> CBMS["CBMS Queue (QueuedPendingConnector / OnHold)"]
    Issued --> Pay["Payments, Allocations & Credit Notes"]
```

### Facility/Client Scope & Mutation Sequence Diagram

```mermaid
sequenceDiagram
    participant U as User
    participant W as BillingWorkbenchPage
    participant RM as requestManager
    participant API as Backend WebApi

    U->>W: Change Client or Active Facility
    W->>RM: abortScope("route")
    W->>W: Increment scopeGeneration & clear previous data
    U->>W: Trigger Mutation (e.g. Approve Invoice)
    W->>W: useSingleFlight lockRef = true (blocks double-click)
    W->>API: POST /api/v1/invoices/{id}/approve (X-Facility-Id)
    alt scopeGeneration unchanged
        API-->>W: 200 OK (InvoiceDto)
        W->>W: Update UI & refresh authoritative list
    else scopeGeneration changed mid-flight
        W->>W: Drop stale callback & keep new scope clean
    end
```

---

## 5. Responsive Verification & Live Real-Backend Evidence

- **Real-Backend Live Playwright E2E (`e2e-live/mdm36-live-billing.spec.ts`):**
  - Executed against live ASP.NET Core WebApi + PostgreSQL 16 + Redis 7 in CI [Run #347 (`47526979956`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47526979956).
  - Verified live login, `/app/billing` navigation, persisted Rate Card & Billing Period creation, CBMS pre-connector notice, Tax Masters rendering, Client portal RBAC isolation (`/app/admin/tax-jurisdictions` -> `403 Forbidden`), and zero horizontal overflow across desktop (`1440x900`), tablet (`768x1024`), and mobile (`375x812`), uploading screenshots to CI artifact `mdm26-live-e2e-artifacts` (`docs/audits/mdm36-live/billing-*.png`).

---

## 6. Automated Test Results

- **Frontend Production Build (`npm run build`: `tsc --noEmit && vite build`):** Passed (`0` TypeScript errors, built in `10.43s`).
- **Focused & Full Frontend Vitest (`npx vitest run --maxWorkers=1`):** `15 passed (15)` test files, `127 passed (127)` tests (`83.91s`), including 5 new tests in [`billing-tax-workbench.test.tsx`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/test/billing-tax-workbench.test.tsx).
- **Full `.NET` Regression (`dotnet test tests\Warehouse3PL.UnitTests\Warehouse3PL.UnitTests.csproj --no-build`):** `1,565` passed, `0` failed, `0` skipped (`2 m 55 s`).
- **GitHub Actions CI ([Run #347](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47526979956)):** `WORKFLOW_RUN_CONCLUSION_SUCCESS` (`8m 8s`) across `.NET Unit & Security Regression Tests`, `rollback-retry` (PostgreSQL 16 + Redis 7 `PG-1`–`PG-127`), and `MDM-2.6 Live Backend Playwright E2E` (including `mdm36-live-billing.spec.ts`).

---

## 7. Remaining Limitations & Unsupported Backend Operations

- **No payment-void endpoint:** `PaymentsController` supports `/reverse` only; UI exposes `Reverse` exclusively.
- **No standalone draft invoice creation/line edit endpoints:** Draft invoices are created exclusively via committed Billing Runs (`POST /api/v1/billing/runs`).
- **No external CBMS dispatch or acknowledgement states:** External IRD/CBMS submission remains deferred to **MDM-5.2**; UI displays only internal pre-connector states (`QueuedPendingConnector`, `ReadyForDispatch`, `OnHold`, `Cancelled`).
- **No ADR-007 JSON schemas added for `TaxJurisdiction`, `TaxRateRule`, `ClientTaxProfile`:** Implemented as dedicated frontend views per the MDM-3.6 frontend-only boundary while preserving existing `/app/admin/legal-entities` and `/app/admin/fx-rates`.

---

## 8. Repository State Confirmation

- **`main` & `origin/main`:** Unchanged at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- **Preserved untracked artifacts:** `docs/Phase6_7_8_Discovery.md` and `mapnav/`.
- **Next Stage:** `MDM-3.7` (not started; awaiting authorization).

---

## 9. R01–R04 Consolidated Acceptance Remediation & Final Verification Closure

### Remediation Summary
- **R01 — Scope Isolation & Authorization Consistency:** Added `useScopeGuard(scopeGeneration, clientId, facilityId)` across all billing panels, cleared/revalidated client selections on active facility change, implemented searchable/paginated client loading (`clientFetchGenRef` stale-response rejection), aligned `canViewPayments` and client-side `TaxMastersPanel` permissions, and closed/cleared edit modals on scope change.
- **R02 — Enum, Currency & Mutation Safety:** Replaced stale frontend `ACTIVITY_TYPES` / `BillableActivityType` mappings with authoritative backend `BillableActivityType.cs` values, propagated the selected client's authoritative currency into `RateCardsPanel` and `PaymentsAndArPanel`, added `isAmbiguousMutationError` + `ambiguousLock` (cleared only on successful authoritative refresh), bound `ConfirmActionModal` to `boundContextKey`, preserved `0`-day `paymentTermsDays`, and preserved payment idempotency keys across modal close/reopen on ambiguous failures.
- **R03 — CBMS Readiness & Queue Accuracy:** Gated `Mark Ready` on `isTaxBreakdownResolved === true` with explicit explanation, rendered distinct `Tax Resolved` / `Tax Unresolved` badges, suppressed ordinary `Cancel` on active mandatory entries, and guarded `reconcile*` callbacks with `useScopeGuard`.
- **R04 — Live End-to-End Commercial Workflow:** Extended [`mdm36-live-billing.spec.ts`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/e2e-live/mdm36-live-billing.spec.ts) to execute the full real-backend workflow (Client/LegalEntity/TaxJurisdiction/TaxRateRule setup -> RateCard -> Schedule -> `InboundReceiving`/`PALLET`/`250` -> `/api/v1/rate-cards/effective-rate` -> Batch Rating `1` rated / `0` missing / `500` total -> Dry-Run Preview -> Committed Run -> Invoice Approve & Issue -> Credit Note Draft & Issue -> Payment Record & Allocate -> Customer Statement -> persisted backend assertions `PartiallyPaid (5)`, `totalAmount: 500`, `paidAmount: 200`, `outstandingBalance: 300` -> CBMS Readiness -> Tablet `768x1024` & Mobile `375x812` modal -> `/app/admin/tax-jurisdictions` `Tax Jurisdictions` `level: 4` -> Client Portal RBAC `403 Forbidden`).

### Final Verification Results (`10d77dc5037fa6727517a9f14ae598792f8423cd`)
- **Frontend Production Build (`npm run build`: `tsc --noEmit && vite build`):** Passed (`0` errors, `13.10s`, run after final production code edit `2bb8a5e`; `98f77dc` and `10d77dc` modified only `e2e-live/mdm36-live-billing.spec.ts`).
- **Frontend Unit & Regression (`npx vitest run --maxWorkers=1`):** `15 passed (15)` test files, `129 passed (129)` tests (`92.53s`), including 7 tests in [`billing-tax-workbench.test.tsx`](file:///C:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/src/test/billing-tax-workbench.test.tsx).
- **`.NET` Unit & Security Regression (`dotnet test`):** `1,565` passed, `0` failed, `0` skipped.
- **GitHub Actions CI ([Run #363](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47626414153)):** `completed / success` (`3/3` jobs passed: `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)`, `.NET Unit & Security Regression Tests`, and `rollback-retry` `PG-1`–`PG-127`).
