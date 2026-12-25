# MDM-3.1 — Financial & Tax Master Foundations Implementation Report

- **Status:** **Accepted & Closed** (December 3, 2026 — including R01–R03, C01, and final micro-correction)
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Accepted Baseline:** `6e244daaf316f4cf12004ac9983bcdee981855f2`
- **Initial Implementation SHA:** `29526a13e51c14fadc48372926d34927ffd9abdc` (CI Run [#47048189103](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47048189103))
- **Final Accepted Implementation Baseline:** `946a8ab0d4a1f28a6fadae92639754a5f96066dc`
- **Final Verified CI Run:** [GitHub Actions Run #47073674451](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47073674451) (`3/3` jobs passed: `.NET` `1,543/1,543`, `PG-118` passed, `Live Playwright` `2/2`)
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`

---

## 1. Roadmap Reconciliation

Updated [`Post_MDM_2_Remaining_Execution_Roadmap.md`](file:///c:/Code/3PL_Warehouse_Logistics/docs/Post_MDM_2_Remaining_Execution_Roadmap.md) to:
- Separate **`TD-01`** (`StockOnHand` handling-unit uniqueness migration) from `MDM-3.1` into its own standalone stage.
- Divide `MDM-3` into seven independently accepted stages (`MDM-3.1` financial/tax masters, `MDM-3.2` tax resolution & immutable snapshots, `MDM-3.3` billing/rate-card APIs, `MDM-3.4` invoicing/payments/locked sequencing, `MDM-3.5` CBMS readiness, `MDM-3.6` billing/tax frontend, `MDM-3.7` consolidated MDM-3 acceptance).
- Separate mandatory frontend surfaces (`MDM-3.6`, `MDM-4`, `MDM-5`, `MDM-6`) from optional analytics enhancements (`Phase 7.5`, `TD-06`).

---

## 2. Existing Functionality Reused

- **`LegalEntity.ValidateTaxRegistration` ([LegalEntity.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Facilities/LegalEntity.cs#L187)):** Reused country-specific tax identifier validation (`NP` 9-digit PAN/VAT, `US` 9-digit EIN, general 4–50 alphanumeric/hyphen) and existing `TaxIdentifierType` enum.
- **`CountryProfile`, `CurrencyMaster`, `AdministrativeDivision`, `LegalEntity`, `Client`:** Reused as `DeleteBehavior.Restrict` foreign keys and active-reference validators.
- **`CompliancePlatformAuthorization` & `Permissions` ([Permissions.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Constants/Permissions.cs)):** Reused DB-authoritative Staff permission checks (`Global.ComplianceManage`, `Global.ComplianceView`, `Billing.ManageRates`, `Billing.View`, `Clients.View`, `Clients.Edit`).
- **`ConfigurationScopeMapper` & `ConfigurationConsistencyService` ([ConfigurationScopeMapper.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/ConfigurationScopeMapper.cs#L130-L153)):** Wired `TaxJurisdiction`, `TaxRateRule`, and `ClientTaxProfile` into `Country`, `LegalEntity`, `Client`, and `Global` scope epoch & outbox invalidation.

---

## 3. Implemented Entities & APIs

- **Enums ([TaxMasterEnums.cs](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Enums/TaxMasterEnums.cs)):** `TaxJurisdictionLevel`, `TaxType`, `TaxExemptionStatus`, `TaxCalculationBasis`.
- **Entities:**
  - [`TaxJurisdiction.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/TaxJurisdiction.cs): Country/division-scoped tax jurisdiction with `JurisdictionCode` uniqueness, `ConfigRevision`, active lifecycle guard, and soft-delete protection when referenced by rules or client profiles.
  - [`TaxRateRule.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/TaxRateRule.cs): Effective-dated configurable tax rule (`TaxType`, `ExemptionTreatment`, `CalculationBasis`, `RatePercentage`, optional `LegalEntityId` and `ApplicableActivityCategory`, `StatutoryReference`), zero-rate check for `ZeroRated`/`Exempt`, and active overlap rejection (`409 Conflict`).
  - [`ClientTaxProfile.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/ClientTaxProfile.cs): Tenant-scoped (`ITenantEntity`) client tax registration & exemption profile with `EffectiveFromUtc`/`EffectiveToUtc` non-overlap enforcement and cross-tenant isolation.
- **API Controllers:**
  - [`TaxJurisdictionsController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/TaxJurisdictionsController.cs) (`api/v1/tax-jurisdictions`)
  - [`TaxRateRulesController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/TaxRateRulesController.cs) (`api/v1/tax-rate-rules`)
  - [`ClientTaxProfilesController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/ClientTaxProfilesController.cs) (`api/v1/client-tax-profiles`)

---

## 4. Migration & Database Constraints

- **Migration:** [`20261203054837_MDM3_1_FinancialAndTaxMasters.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261203054837_MDM3_1_FinancialAndTaxMasters.cs) (scoped strictly to `tax_jurisdictions`, `tax_rate_rules`, `client_tax_profiles`).
- **Constraints & Indexes:**
  - Filtered unique indexes: `ix_tax_jurisdictions_jurisdiction_code` and `ix_tax_rate_rules_tax_jurisdiction_id_rule_code` (`is_deleted = false`).
  - Check constraints: `ck_tax_rate_rules_effective_window`, `ck_tax_rate_rules_rate_bounds`, `ck_tax_rate_rules_exempt_zero_rate`, `ck_client_tax_profiles_effective_window`.
  - PostgreSQL `btree_gist` exclusion constraints: `ex_tax_rate_rules_active_no_overlap` and `ex_client_tax_profiles_active_no_overlap` (`WHERE is_active = true AND is_deleted = false`).

---

## 5. Verification Results

- **Targeted `.NET` Tests ([Mdm31FinancialAndTaxMastersTests.cs](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm31FinancialAndTaxMastersTests.cs)):** `2 / 2` passed locally (`20s`) covering domain invariants, effective windows, `409 Conflict` overlap rejection, lifecycle protection, RBAC/cross-tenant isolation, and `ConfigurationScopeEpoch` / outbox emission.
- **CI Run [#47048189103](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47048189103) (`29526a13e51c14fadc48372926d34927ffd9abdc`):**
  - `.NET Unit & Security Regression Tests`: `1,542 / 1,542` passed (`0` failed, `0` skipped, `2m 4s`).
  - `rollback-retry` (`Phase73PostgresCheck`): `PG-1`–`PG-118` passed, including [`Mdm31PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm31PostgresCheck.cs) (`PG-118`) verifying PostgreSQL `EXCLUDE USING gist` (`23P01`) rejection and `ConfigurationScopeEpoch`/outbox persistence on live PostgreSQL 16.
  - `MDM-2.6 Live Backend Playwright E2E`: `2 / 2` passed (`33.4s`).

---

## 6. Remaining Dependencies

- **`MDM-3.2`:** Tax resolution engine and immutable tax/legal-entity snapshot columns on `Invoice`, `OutboundOrderLine`, `Shipment`, and `BillOfLading`.
- **`TD-01`:** Standalone `StockOnHand` `handling_unit_id` uniqueness migration (excluded from `MDM-3.1`).
- **`MDM-3.3`–`MDM-3.7`:** Billing/RateCard APIs, Invoicing/Payments, CBMS readiness, Billing frontend, and MDM-3 acceptance gate.
