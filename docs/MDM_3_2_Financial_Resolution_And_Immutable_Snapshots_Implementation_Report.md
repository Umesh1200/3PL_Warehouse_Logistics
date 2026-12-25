# MDM-3.2 — Financial Configuration Resolution & Immutable Snapshots Implementation Report

**Date:** December 4, 2026  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Baseline:** `3024c230d5cdfdded406f09d6cd6b9b55f8fee8e`  
**Initial Implementation SHA:** `f82497b5a1f2dc3b3e5d86fb7024c379723e95ce` ([CI Run #47119372570](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47119372570))  
**Final Accepted Implementation SHA:** `5091979e9ca9d9078a80f7b84b9b6f89a92d6169`  
**Final Verified CI Run:** [GitHub Actions Run #47258955045](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47258955045) (`3/3` jobs passed)  
**Status:** **Accepted & Closed** (see also [MDM_3_2_Acceptance_Remediation_Report.md](file:///c:/Code/3PL_Warehouse_Logistics/docs/MDM_3_2_Acceptance_Remediation_Report.md) and [MDM_3_2_C01_Correction_Report.md](file:///c:/Code/3PL_Warehouse_Logistics/docs/MDM_3_2_C01_Correction_Report.md))

---

## 1. Financial Configuration Resolution & Precedence

- **Contract & Service:**
  - [`IFinancialConfigurationResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Interfaces/IFinancialConfigurationResolver.cs): Defines `FinancialResolutionRequest`, `ResolvedFinancialConfiguration`, and `IFinancialConfigurationResolver.ResolveAsync(...)` returning the existing `Warehouse3PL.Application.Common.Models.ResolvedConfigurationResult<ResolvedFinancialConfiguration>`.
  - [`FinancialConfigurationResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/FinancialConfigurationResolver.cs): Registered in [`DependencyInjection.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/DependencyInjection.cs).
- **Deterministic Precedence & Validation:**
  1. **Facility vs. LegalEntity Separation:** Physical `Facility` (`FacilityId`, `FacilityCode`, `FacilityCountryCode`) is resolved separately from issuing `LegalEntity` (`LegalEntityId`, `LegalCode`, `LegalName`, `SellerCountryCode`, `SellerTaxIdentifierType`, `SellerTaxRegistrationNumber`, `IsCbmsMandated`). Missing or inactive `LegalEntity` fails closed (`MISSING_LEGAL_ENTITY` / `LEGAL_ENTITY_NOT_FOUND_OR_INACTIVE`).
  2. **Client & `ClientTaxProfile`:** Active `Client` + active effective-dated `ClientTaxProfile`s matching `LegalEntity.CountryCode` (and optional `TaxJurisdictionId`). Multiple matches require a unique `IsDefaultForJurisdiction`; otherwise rejected (`AMBIGUOUS_CLIENT_TAX_PROFILE`). `Exempt` profiles require a non-empty, non-expired `ExemptionCertificateNumber` (`INVALID_TAX_EXEMPTION_CERTIFICATE`).
  3. **`TaxJurisdiction`:** Explicit `TaxJurisdictionId` or `ClientTaxProfile.TaxJurisdictionId`, or unique active `National` / country jurisdiction; country mismatches or ambiguities fail closed (`TAX_JURISDICTION_COUNTRY_MISMATCH`, `AMBIGUOUS_TAX_JURISDICTION`, `MISSING_TAX_JURISDICTION`).
  4. **4-Tier `TaxRateRule` Specificity (when `RequireTaxRule = true`):**
     - Tier 4 (`ENTITY_AND_ACTIVITY`): `LegalEntityId == legalEntity.Id` and `ApplicableActivityCategory == activity`
     - Tier 3 (`ENTITY_GENERAL_ACTIVITY`): `LegalEntityId == legalEntity.Id` and `ApplicableActivityCategory == null`
     - Tier 2 (`GENERAL_ENTITY_ACTIVITY`): `LegalEntityId == null` and `ApplicableActivityCategory == activity`
     - Tier 1 (`GENERAL_ENTITY_AND_ACTIVITY`): `LegalEntityId == null` and `ApplicableActivityCategory == null`
     - Zero matches -> `MISSING_TAX_RATE_RULE`; >1 match in the winning tier -> `AMBIGUOUS_TAX_RATE_RULE`. No hardcoded tax rates or silent zero-tax fallback.
  5. **`CountryCompliancePolicy` & Currency/FX:** Resolves highest-version `VerifiedApproved` active policy (`RequireCompliancePolicy` fail-closed if requested) and validates active `CurrencyMaster` codes + `IFxConversionService` FX rate when `TransactionCurrencyCode != LegalEntity.DefaultCurrencyCode`.
- **Authoritative DB Epoch Verification:** Uses `IConfigurationConsistencyService.GetOrLoadVerifiedWithDiagnosticsAsync` across `LegalEntity`, `Client`, `Country`, and `Global` scopes so stale L1/Redis cache entries are detected and evicted whenever PostgreSQL `ConfigurationScopeEpoch` advances.

---

## 2. Immutable Transaction Snapshots & Capture Points

| Entity | Capture Point | Captured Fields (Nullable for Legacy Compatibility) |
| :--- | :--- | :--- |
| **`Invoice`** ([`Invoice.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/Invoice.cs)) | [`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs) (`ApplyFinancialSnapshot`), locked on `Invoice.Issue(...)` (`IsFinancialSnapshotLocked = true`) | Seller `LegalEntity` identity/TIN/CBMS/revision, buyer `ClientTaxProfile`/exemption/cert/revision, `TaxJurisdiction`/revision, `TaxRateRule`/basis/revision, `ConfigScopeEpochSnapshot`, `ReportingCurrencyCode`, `ExchangeRate`, `FxEffectiveDateUtc`, `BaseCurrencyTotalAmount`, `SnapshotCapturedAtUtc` |
| **`OutboundOrderLine`** ([`OutboundOrderLine.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Outbound/OutboundOrderLine.cs)) | [`ShipmentConsolidationService.ConfirmDispatchAsync`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/ShipmentConsolidationService.cs) (`CaptureFulfillmentSnapshotIfUnset`, `RequireTaxRule: false`) | `IssuingLegalEntityId`, `IssuingLegalCode`, `IssuingCountryCode`, `LegalEntityConfigRevision`, `TransactionCurrencyCode`, `TaxTreatmentSnapshot`, `ClientTaxProfileId`, `ClientTaxProfileConfigRevision`, `SnapshotCapturedAtUtc` |
| **`Shipment`** ([`Shipment.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Outbound/Shipment.cs)) | [`ShipmentConsolidationService.ConfirmDispatchAsync`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/ShipmentConsolidationService.cs) (`CaptureDispatchSnapshot`, `RequireTaxRule: false`) | `IssuingLegalEntityId`, `IssuingLegalCode`, `IssuingLegalName`, `IssuingCountryCode`, `LegalEntityConfigRevision`, `OriginFacilityCountryCode`, `CurrencyCode`, `CompliancePolicyId`, `CompliancePolicyCode`, `CompliancePolicyVersion`, `SnapshotCapturedAtUtc` |
| **`BillOfLading`** ([`BillOfLading.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Outbound/BillOfLading.cs)) | [`ShipmentConsolidationService.GenerateBillOfLadingAsync`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Shipping/ShipmentConsolidationService.cs) (`CaptureIssuanceSnapshot`, `RequireTaxRule: false`) | `IssuingLegalEntityId`, `IssuingLegalCode`, `IssuingLegalName`, `IssuingTaxRegistrationNumber`, `IssuingCountryCode`, `LegalEntityConfigRevision`, `BuyerTaxRegistrationNumber`, `CurrencyCode`, `CompliancePolicyId`, `CompliancePolicyCode`, `CompliancePolicyVersion`, `SnapshotCapturedAtUtc` |

- **Used `TaxRateRule` Protection ([`TaxRateRuleFeatures.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/TaxMasters/TaxRateRuleFeatures.cs)):**
  - `UpdateTaxRateRuleCommandHandler` blocks retroactive changes to effective window, rate, tax type, exemption treatment, calculation basis, jurisdiction, legal entity, or activity category (`TAX_RULE_USED_BY_FINALIZED_INVOICE`) when referenced by non-Draft / snapshot-locked invoices.
  - `DeleteTaxRateRuleCommandHandler` blocks deletion (`TAX_RULE_REFERENCED_BY_INVOICE`) when referenced by any invoice; forward supersession via `UpdateTaxRateRuleStatusCommandHandler` (`IsActive = false`) remains allowed.

---

## 3. Reused Functionality & Additive Migration

- **Reused:** `ResolvedConfigurationResult<T>`, `IConfigurationConsistencyService` / `ConfigurationScopeEpoch`, `IFxConversionService` / `FxRateProvider`, `CountryCompliancePolicy`, `TaxJurisdiction`, `TaxRateRule`, `ClientTaxProfile`, `LegalEntity`, `BillingRunService`, `InvoiceService`, and `ShipmentConsolidationService`.
- **Additive Migration:** [`20261203124120_Mdm32FinancialSnapshots.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261203124120_Mdm32FinancialSnapshots.cs) adds nullable snapshot columns on `invoices`, `outbound_order_lines`, `shipments`, and `bills_of_lading`, `is_financial_snapshot_locked` (`defaultValue: false`) on `invoices`, and `IX_invoices_tax_rate_rule_id`.
- **Legacy Provenance Review:** Pre-MDM-3.2 `Invoice`, `OutboundOrderLine`, `Shipment`, and `BillOfLading` records retain `NULL` financial/legal snapshot columns (never fabricated) and remain readable and operable; any historical records requiring statutory attribution remain flagged for steward provenance review in `Phase 8`.

---

## 4. Verification Results

- **Local Targeted `.NET` Tests (`Mdm32FinancialResolutionAndSnapshotsTests` | `Mdm31FinancialAndTaxMastersTests` | `InvoiceAndAccountsReceivableTests` | `Phase5ComprehensiveCommercialBillingAuditTests`):** `46/46 passed` (`0` failed, `0` skipped).
- **`Phase73PostgresCheck` Build:** `0 Warning(s)`, `0 Error(s)`.
- **GitHub Actions CI ([Run #47119372570](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47119372570)) on `f82497b5a1f2dc3b3e5d86fb7024c379723e95ce`:**
  - **`.NET Unit & Security Regression Tests` (`144298948841`):** `success` — `Failed: 0, Passed: 1546, Skipped: 0, Total: 1546`.
  - **`rollback-retry` (`144298949509`):** `success` — `PG-1` through `PG-119` passed, including `[PASS] PG-119: MDM-3.2 Financial configuration resolution, epoch-verified cache eviction, immutable snapshots, used-rule protection, and legacy compatibility passed.`
  - **`MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`144298949728`):** `success` — `2 passed`.
- **Final Formal Closure Regression Baseline ([Run #47258955045](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47258955045) on `5091979e9ca9d9078a80f7b84b9b6f89a92d6169` — `3/3` jobs passed):**
  - **`.NET`:** `1,548/1,548` passed.
  - **PostgreSQL 16 + Redis 7:** `PG-119` passed, including concurrent invoice approval versus tax-rule mutation.
  - **Live Playwright:** `2/2` passed.
