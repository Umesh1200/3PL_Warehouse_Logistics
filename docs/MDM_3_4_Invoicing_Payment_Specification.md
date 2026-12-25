# MDM-3.4 — Invoicing, Payment & Locked Sequencing Specification

**Date:** December 4, 2026  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted MDM-3.3 Baseline:** `d99923ced3e9fea58eb8e7aa1fa02399e205fbbe` (docs `414df8c7e5a2e9224944548a8be45491c7b8a988`)  
**Scope:** `InvoicesController`, `PaymentsController`, locked `InvoiceSequence` (Nepal BS `2083/84` Shrawan 1 + US Gregorian), `LegalEntity` / tax / immutable snapshot integration, and AR concurrency & idempotency hardening.

---

## 1. Architecture & Reuse Principles
- Reuse existing `IInvoiceService` (`InvoiceService`), `IAccountsReceivableService` (`AccountsReceivableService`), `IDisputeManagementService` (`DisputeManagementService`), `BillingAuthorization`, `IFinancialConfigurationResolver`, and `InvoiceSequenceAllocator`.
- Zero duplicate tables; extend `InvoiceSequence` and `CustomerPayment` via a single additive migration (`Mdm34LockedInvoiceSequencing`).
- Non-uniform API lifecycle: `Invoice`, `CreditNote`, `CustomerPayment`, and `InvoiceSequence` expose only `GET` and explicit lifecycle `POST` actions (no retroactive `PUT` or hard `DELETE`).

---

## 2. Additive Schema Extension (`Mdm34LockedInvoiceSequencing`)
1. **`invoice_sequences` (`InvoiceSequence`):**
   - `fiscal_year_label` (`varchar(16)`, nullable in schema, backfilled to `fiscal_year::text`, e.g., `"2026"` for US, `"2083/84"` for NP).
   - `country_code` (`varchar(2)`, nullable).
   - `legal_entity_id` (`uuid`, nullable).
   - Preserves unique index `ix_invoice_sequences_client_year_prefix` on `(client_id, fiscal_year, prefix)` so existing `ON CONFLICT` locking remains intact.
2. **`customer_payments` (`CustomerPayment`):**
   - `idempotency_key` (`varchar(128)`, nullable).
   - Filtered unique index `ix_customer_payments_client_idempotency` on `(client_id, idempotency_key) WHERE idempotency_key IS NOT NULL`.

---

## 3. REST API Surface & Authorization Matrix

### 3.1 `InvoicesController` (`/api/v1/invoices`)
| Endpoint | Auth Mode | Scope Rules |
| :--- | :--- | :--- |
| `GET /api/v1/invoices` | `Read` (`billing:view`) | `Client` self-scoped; Staff restricted to `AssignedFacilityId`; `SuperAdmin` platform-wide. |
| `GET /api/v1/invoices/{invoiceId}` | `Read` (`billing:view`) | Authorizes against `invoice.ClientId` & `invoice.FacilityId`. |
| `POST /api/v1/invoices/{invoiceId}/approve` | `ExecuteBilling` (`billing:generate-invoices`) | Rejects facility-scoped Staff on client-wide (`FacilityId == null`) invoices; validates snapshot & `TaxRateRule.ConfigRevision` under `LegalEntity` + `TaxJurisdiction` locks. |
| `POST /api/v1/invoices/{invoiceId}/issue` | `ExecuteBilling` | Serialized under `ExecuteWithInvoiceSequenceLockAsync`; enforces `IsFinancialSnapshotLocked` when snapshot exists. |
| `POST /api/v1/invoices/{invoiceId}/void` | `ExecuteBilling` | Serialized under `ExecuteWithInvoiceSequenceLockAsync`; blocks voiding `Paid` or CBMS-mandated issued invoices (`CBMS_ISSUED_INVOICE_IMMUTABLE` -> use CreditNote). |
| `GET /api/v1/invoices/credit-notes` & `/{creditNoteId}` | `Read` | Scoped via `ClientId` and `OriginalInvoice.FacilityId`. |
| `POST /api/v1/invoices/{invoiceId}/credit-notes` | `ExecuteBilling` | Allocates locked `CRN` sequence using invoice's country/fiscal year (`2083/84` for NP, `2026` for US). |
| `POST /api/v1/invoices/credit-notes/{creditNoteId}/issue` | `ExecuteBilling` | Serialized under `ExecuteWithInvoiceSequenceLockAsync`. |
| `POST /api/v1/invoices/credit-notes/{creditNoteId}/apply` | `ExecuteBilling` | Enforces `creditNote.ClientId == invoice.ClientId`; serialized under `ExecuteWithInvoiceSequenceLockAsync`. |
| `POST /api/v1/invoices/credit-notes/{creditNoteId}/void` | `ExecuteBilling` | Serialized under `ExecuteWithInvoiceSequenceLockAsync`. |
| `GET /api/v1/invoices/{invoiceId}/disputes` & `/disputes/{disputeId}` | `Read` | Scoped via `ClientId` and `Invoice.FacilityId`. |
| `POST /api/v1/invoices/{invoiceId}/disputes` | `ExecuteBilling` | Submits dispute under `ExecuteWithInvoiceSequenceLockAsync`. |
| `POST /api/v1/invoices/disputes/{disputeId}/review` | `ExecuteBilling` | Reviews dispute under `ExecuteWithInvoiceSequenceLockAsync`. |
| `POST /api/v1/invoices/disputes/{disputeId}/resolve` | `ExecuteBilling` | Resolves dispute + optional `CRN` issuance/application under `ExecuteWithInvoiceSequenceLockAsync`. |

### 3.2 `PaymentsController` (`/api/v1/payments`)
| Endpoint | Auth Mode | Scope Rules |
| :--- | :--- | :--- |
| `GET /api/v1/payments` | `Read` (`billing:view`) | `Client` self-scoped; Staff restricted to accessible `ClientId` (`allowClientWideForScopedStaffMutation: false` for reads uses `ClientFacilityAccess`). |
| `GET /api/v1/payments/{paymentId}` | `Read` | Authorizes against `payment.ClientId`. |
| `POST /api/v1/payments` | `ExecuteBilling` | Client-level mutation (`FacilityId == null`): `SuperAdmin` authorized, facility-scoped Staff rejected (`403`). Idempotent via `IdempotencyKey`. |
| `POST /api/v1/payments/{paymentId}/allocate` | `ExecuteBilling` | Enforces `payment.ClientId == invoice.ClientId`; serialized under `ExecuteWithInvoiceSequenceLockAsync` (`invoiceId`) + `PAYMENT` lock. |
| `POST /api/v1/payments/{paymentId}/reverse` | `ExecuteBilling` | Serialized under transaction with deterministic `InvoiceId`-ordered locks + `PAYMENT` lock. |
| `GET /api/v1/payments/statements` | `Read` | Client AR statement & aging buckets for `(clientId, asOfDate, currency)`. |

---

## 4. Locked Fiscal Sequencing (`NP` Shrawan 1 & `US` Gregorian)
- `InvoiceSequenceFiscalResolver`:
  - For `CountryCode == "NP"`: looks up `BikramSambatCalendarMonth` (`AsNoTracking`) for `DateOnly.FromDateTime(effectiveAtUtc)` -> `FiscalYear = BsMonth >= 4 ? BsYear : BsYear - 1`, `FiscalYearLabel = FiscalYearLabel` (e.g. `"2083/84"`), `CountryCode = "NP"`. Fails closed (`BS_CALENDAR_MISSING`) if catalog entry is missing.
  - For `US` and other countries: `FiscalYear = effectiveAtUtc.Year`, `FiscalYearLabel = FiscalYear.ToString()`.
- `InvoiceSequence.NextNumber(clientCode)` formats `{Prefix}-{FiscalYearLabel ?? FiscalYear.ToString()}-{CLIENT_CODE}-{SEQUENCE:D6}` (e.g., `INV-2083/84-CLI01-000001` or `INV-2026-CLI01-000001`).

---

## 5. Verification Plan (`PG-126` & Unit Tests)
- Unit tests covering `InvoicesController`, `PaymentsController`, RBAC/facility isolation, CBMS issued-invoice void guard, cross-tenant payment/credit-note rejection, idempotent payments, and `NP` (`2083/84`) vs `US` (`2026`) sequencing.
- Live PostgreSQL 16 verification (`PG-126` in `Mdm34PostgresCheck.cs`):
  - `NP` (`13%` VAT, `2083/84` locked sequence, CBMS immutability) and `US` (`8.25%` tax, `2026` locked sequence) end-to-end invoice -> approve -> issue -> payment -> statement.
  - Concurrent `AllocatePaymentAsync` against same payment & invoice.
  - Concurrent `RecordPaymentAsync` with identical `IdempotencyKey`.
  - Concurrent `ApproveInvoiceAsync` vs `TaxRateRule` mutation (stale `ConfigRevision` rejected).
  - Multi-context stale-cache rejection (Context A mutates rule without Redis propagation -> Context B rejects).
