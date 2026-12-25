# MDM-3.4 — Invoicing, Payment & Locked Sequencing Implementation Report

**Date:** December 4, 2026  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Prior Baseline (MDM-3.3 Accepted):** `d99923ced3e9fea58eb8e7aa1fa02399e205fbbe` (docs `414df8c7e5a2e9224944548a8be45491c7b8a988`)  
**MDM-3.4 Implementation SHA:** `b1993bf978c22ef8f0bdf2776657ff56bef09bcf` (core implementation `46b412767bc33db1fdd548279011cb7295b0c945` + NP calendar unseeded fallback `8b9165c66b9aa944408acd2b90170eee5cb43872` + `PG-126` verification alignment `b1993bf978c22ef8f0bdf2776657ff56bef09bcf`)  
**Verified CI Run:** [GitHub Actions Run #47339681796](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47339681796) — `completed / success` (`3/3` jobs passed)  
**Additive Migration:** `20261204110755_Mdm34LockedInvoiceSequencing`  
**Status:** Submitted for MDM-3.4 Independent Acceptance Gate

---

## 1. Delivered Capabilities

### 1.1 Additive Schema & Locked Fiscal Sequencing
- **Migration ([`20261204110755_Mdm34LockedInvoiceSequencing.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261204110755_Mdm34LockedInvoiceSequencing.cs)):**
  - Added nullable `fiscal_year_label` (`varchar(16)`), `country_code` (`varchar(2)`), and `legal_entity_id` (`uuid`) to `invoice_sequences`, with historical backfill `fiscal_year_label = CAST(fiscal_year AS character varying(16))`.
  - Added nullable `idempotency_key` (`varchar(128)`) to `customer_payments` with filtered unique index `ix_customer_payments_client_idempotency` on `(client_id, idempotency_key) WHERE idempotency_key IS NOT NULL`.
- **Fiscal Sequencing ([`InvoiceSequenceFiscalResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/InvoiceSequenceFiscalResolver.cs), [`InvoiceSequenceAllocator.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/InvoiceSequenceAllocator.cs), [`InvoiceSequence.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/InvoiceSequence.cs)):**
  - Resolves Nepal (`NP`) Shrawan 1 fiscal year labels (`2083/84` -> `INV-2083/84-...`, `CRN-2083/84-...`) via `BikramSambatCalendarMonth` (`AsNoTracking`), failing closed (`BS_CALENDAR_MISSING`) when the calendar catalog is seeded and no entry matches, while preserving Gregorian (`2026`) sequencing for `US` and legacy unseeded test DBs.
  - Wired into [`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs), [`InvoiceService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/InvoiceService.cs) (`CreateCreditNoteAsync`), and [`DisputeManagementService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/DisputeManagementService.cs) (`ResolveDisputeAsync`).

### 1.2 Controllers & Authorization
- **[`InvoicesController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/InvoicesController.cs) (`/api/v1/invoices`):**
  - Exposes `GET` list/detail for invoices, credit notes, and disputes (`Permissions.Billing.View`) and lifecycle `POST` actions (`approve`, `issue`, `void`, `credit-notes`, `credit-notes/{id}/issue|apply|void`, `disputes`, `disputes/{id}/review|resolve`) under `Permissions.Billing.GenerateInvoices`.
  - Enforces `BillingAuthorization` (`Client` read-only self-scoped, facility-scoped `Staff` restricted to `AssignedFacilityId` and blocked from client-wide mutations, `SuperAdmin` platform-wide), deriving all actor `UserId` values from `scope.Caller.UserId`.
  - Enforces non-uniform API lifecycle (no `PUT` or `DELETE`).
- **[`PaymentsController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/PaymentsController.cs) (`/api/v1/payments`):**
  - Exposes `GET` list/detail and `GET /statements` (`Permissions.Billing.View`) and `POST` `RecordPayment`, `Allocate`, and `Reverse` (`Permissions.Billing.GenerateInvoices`, `allowClientWideForScopedStaffMutation: false`).

### 1.3 Service-Layer Integrity, Concurrency & Bug Fixes
- **[`InvoiceService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/InvoiceService.cs):**
  - Serialized `IssueInvoiceAsync`, `VoidInvoiceAsync`, `IssueCreditNoteAsync`, `ApplyCreditNoteToInvoiceAsync`, and `VoidCreditNoteAsync` under `ExecuteWithInvoiceSequenceLockAsync` with `ReloadTrackedEntityIfUnchangedAsync`.
  - Enforced CBMS issued-invoice immutability (`CBMS_ISSUED_INVOICE_IMMUTABLE` when `IsCbmsMandatedSnapshot == true && Status != Draft`, requiring Credit Note issuance) and cross-tenant `creditNote.ClientId == invoice.ClientId` validation.
- **[`AccountsReceivableService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/AccountsReceivableService.cs):**
  - Implemented `IdempotencyKey` deduplication under `CUSTOMER_PAYMENT_IDEM` lock, deterministic `AR_INVOICE` -> `CUSTOMER_PAYMENT_ID` locking on `RecordPaymentAsync` (`AutoAllocate`), `AllocatePaymentAsync`, and `ReversePaymentAsync`, and cross-tenant `payment.ClientId == invoice.ClientId` validation.
  - Fixed missing `.Include(i => i.Lines)` on invoice queries in `RecordPaymentAsync`, `AllocatePaymentAsync`, and `ReversePaymentAsync` so `Invoice.CalculateTotals()` preserves invoice line subtotals during payment application and reversal.
- **[`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs):**
  - Resolved `Client.Currency` when creating `BillableActivity` records instead of defaulting all activities to `"USD"`.

---

## 2. Verification & CI Evidence

- **Unit & HTTP API Tests ([`Mdm34InvoicingAndPaymentsTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm34InvoicingAndPaymentsTests.cs)):**
  - `InvoicesAndPayments_Enforce_Authorization_And_TenantIsolation`
  - `Nepal_And_US_LockedSequencing_And_CbmsImmutability`
- **Live PostgreSQL 16 Verification ([`Mdm34PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm34PostgresCheck.cs), `PG-126`):**
  - `PG-126A`: Dual-country `NP` (`13%` VAT, `2083/84` locked `INV`/`CRN` sequence, CBMS issued-invoice void rejection) and `US` (`8.25%` tax, `2026` locked sequence).
  - `PG-126B`: `Barrier(2)` concurrent `RecordPaymentAsync` with identical `IdempotencyKey` -> single persisted payment.
  - `PG-126C`: `Barrier(2)` concurrent `AllocatePaymentAsync` -> 1 winner, 1 `InvalidDomainStateException` loser.
  - `PG-126D`: Multi-context stale `TaxRateRule.ConfigRevision` rejection (`409 Conflict`) on `ApproveInvoiceAsync`.
- **GitHub Actions CI ([Run #47339681796](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47339681796)) on `b1993bf978c22ef8f0bdf2776657ff56bef09bcf` (`3/3` jobs passed):**
  - **`.NET Unit & Security Regression Tests` (`145063989360`):** `1,558/1,558` passed (`0` failed, `0` skipped; `2 m 18 s`).
  - **`rollback-retry` (`145063989896`):** `PG-1` through `PG-126` passed (`[PASS] PG-126`, `ALL PHASE 7.3, 7.4.0A, 7.4.0B & 7.4.0C POSTGRESQL VERIFICATIONS PASSED CLEANLY!`).
  - **`MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`145063989640`):** `2/2` passed (`36.6s`).
- **Local Frontend Vitest (`src/UI/Nexus3PLFrontend`):** `14/14` test files passed (`122/122` tests passed).
- **Carry-Forward Note (MDM-3.3 -> <= MDM-3.7):** Documented MDM-3.3 residual batch-retry accounting, transient retry, and live PostgreSQL verification items remain tracked for completion no later than MDM-3.7.
- **Repository Preservation:** `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; untracked `docs/Phase6_7_8_Discovery.md` and `mapnav/` preserved untouched. `MDM-3.5` has not been started.
