# MDM-3.2 — Consolidated Acceptance Remediation Report (R01–R03)

**Date:** December 4, 2026  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Baseline:** `661c44d961acc2a3919f97b68281b2f3f5166a02`  
**Remediation Implementation SHA:** `2b4b76340ba25f9d85c8ed75482f3164d2f95793` ([CI Run #47130392991](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47130392991))  
**Final Accepted Implementation SHA:** `5091979e9ca9d9078a80f7b84b9b6f89a92d6169` ([CI Run #47258955045](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47258955045) — `3/3` jobs passed: `.NET` `1,548/1,548`, `PG-119` + concurrency race, `Live Playwright` `2/2`)  
**Status:** **Accepted & Closed** (completed with [MDM_3_2_C01_Correction_Report.md](file:///c:/Code/3PL_Warehouse_Logistics/docs/MDM_3_2_C01_Correction_Report.md))  
**Migrations Added in R01–R03:** `0` (accepted `20261203124120_Mdm32FinancialSnapshots` preserved unchanged)

---

## 1. Remediation Summary (R01–R03)

### R01 — Mandatory Financial Resolution
- **[`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs):**
  - Removed the silent `shouldResolve` bypass when `IFinancialConfigurationResolver` is wired: every newly generated invoice (both `DryRun = true` and `DryRun = false`) now executes mandatory financial configuration resolution.
  - Rejected non-zero request-supplied `TaxRate` overrides (`REQUEST_TAX_RATE_OVERRIDE_PROHIBITED`) and removed the silent `"USD"` currency fallback when `BillableActivity.Currency` is omitted so `LegalEntity.DefaultCurrencyCode` remains authoritative.
  - Added consolidated/mixed-activity group validation: rejects multi-`LegalEntity` consolidated groups (`MIXED_LEGAL_ENTITY_BILLING_GROUP`) and mixed-activity groups whose activity categories resolve to different tax rules, jurisdictions, tax types, calculation bases, exemption treatments, or rates (`INCOMPATIBLE_MIXED_ACTIVITY_TAX_GROUP`).
- **[`FinancialConfigurationResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/FinancialConfigurationResolver.cs):**
  - Rejected unsupported `TaxCalculationBasis` values (`!= NetAmount` -> `UNSUPPORTED_TAX_CALCULATION_BASIS`) and unsupported `TaxExemptionStatus` treatments (`ReverseCharge`, or `ZeroRated`/`Exempt` with non-zero rate -> `UNSUPPORTED_TAX_EXEMPTION_TREATMENT`).

### R02 — Snapshot Finalization and Provenance
- **[`Invoice.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/Invoice.cs) & [`InvoiceService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/InvoiceService.cs):**
  - Moved the snapshot freeze point (`IsFinancialSnapshotLocked = true`) to `Invoice.Approve(...)` and enforced frozen-snapshot verification on `Invoice.Issue(...)`.
  - Blocked approval of un-snapshotted invoices on configured facilities or legal entities (`FINANCIAL_SNAPSHOT_REQUIRED_FOR_APPROVAL`), while preserving genuine legacy invoices (`SnapshotCapturedAtUtc == null`, `LegalEntityId == null`, and no `Facility.DefaultLegalEntityId`) without fabricating historical values.
  - Coordinated `InvoiceService.ApproveInvoiceAsync` with [`TaxRateRuleFeatures.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/TaxMasters/TaxRateRuleFeatures.cs) (`Update`, `Delete`) using `ExecuteWithLegalEntityLocksAsync` and `TAX_JURISDICTION_LIFECYCLE` advisory locks, re-verifying `TaxRateRule.ConfigRevision` before freezing approval.
- **[`FinancialConfigurationResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/FinancialConfigurationResolver.cs):**
  - Populated `FxRateRecordId` from the authoritative approved `FxRateRecord` when `TransactionCurrencyCode != ReportingCurrencyCode`.

### R03 — Transportation Capture Applicability
- **[`ShipmentConsolidationService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/ShipmentConsolidationService.cs):**
  - Scoped `OutboundOrderLine` fulfillment snapshot capture in `ConfirmDispatchAsync` strictly to lines represented in `shipment.Packages` (or `QuantityShipped > 0` when package lines are absent), preserving unshipped partial-order lines untouched.
- **[`IFinancialConfigurationResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Interfaces/IFinancialConfigurationResolver.cs) & [`FinancialConfigurationResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/FinancialConfigurationResolver.cs):**
  - Added optional `CompliancePolicyCode` and obligation/applicability-predicate matching (`SelectApplicablePolicy`) instead of picking an unrelated highest-version country policy.
  - Exempted non-tax transportation operations (`RequireTaxRule: false`) from invoice-specific tax exemption certificate, client-profile ambiguity, and tax-jurisdiction/rule requirements.

---

## 2. Verification Results

- **Local Targeted `.NET` Tests (`Mdm32FinancialResolutionAndSnapshotsTests` | `Mdm31FinancialAndTaxMastersTests` | `InvoiceAndAccountsReceivableTests` | `Phase5ComprehensiveCommercialBillingAuditTests`):** `48/48 passed` (`0` failed, `0` skipped).
- **`Phase73PostgresCheck` Build:** `0 Warning(s)`, `0 Error(s)`.
- **GitHub Actions CI ([Run #47130392991](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47130392991)) on `2b4b76340ba25f9d85c8ed75482f3164d2f95793`:**
  - **`.NET Unit & Security Regression Tests` (`144338165627`):** `success` — `Failed: 0, Passed: 1548, Skipped: 0, Total: 1548`.
  - **`rollback-retry` (`144338164963`):** `success` — `PG-1` through `PG-119` passed, including `[PASS] PG-119: MDM-3.2 Financial configuration resolution, epoch-verified cache eviction, immutable snapshots, used-rule protection, and legacy compatibility passed.`
  - **`MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`144338165617`):** `success` — `2 passed`.
