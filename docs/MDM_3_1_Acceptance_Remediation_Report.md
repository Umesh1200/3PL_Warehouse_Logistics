# MDM-3.1 — Targeted Acceptance Remediation Report (R01–R03)

- **Status:** **Accepted & Closed** (December 3, 2026 — superseded into final accepted MDM-3.1 baseline)
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Remediation Baseline:** `ebfa50790cd2b24ea38f86449e69f48c71c1b2fc`
- **Remediation Implementation SHA:** `2f933abbba39b0bd9f886f91814f43c08ed2ef57` (CI Run [#47051260562](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47051260562))
- **Final Accepted Implementation Baseline:** `946a8ab0d4a1f28a6fadae92639754a5f96066dc`
- **Final Verified CI Run:** [GitHub Actions Run #47073674451](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47073674451) (`3/3` jobs passed: `.NET` `1,543/1,543`, `PG-118` passed, `Live Playwright` `2/2`)
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`

---

## 1. Remediation Summary (R01–R03)

### R01 — Client Tax Profile Authorization
- **File:** [`ClientTaxProfileFeatures.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/TaxMasters/ClientTaxProfileFeatures.cs) (`ClientTaxProfileAuthorizationHelper`)
- **Changes:**
  - Reused [`PartnerMasterAuthorization`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Security/PartnerMasterAuthorization.cs) across all `ClientTaxProfile` queries and commands (`GetAll`, `GetById`, `Create`, `Update`, `UpdateStatus`, `Delete`).
  - Enforced DB-authoritative identity, active `UserStatus`, `RolePermission` checks, facility-to-client access (`ClientFacilityAccess`) for facility-assigned Staff, and `EnsureNoConflictingTenantHeader` / `EnsureNoConflictingFacilityHeader`.
  - Preserved explicitly authorized platform-wide financial administration (`Global.ComplianceManage` / `Billing.ManageRates` for mutations; `Global.ComplianceView` / `Billing.View` for reads) when Staff has no `AssignedFacilityId`.
  - Scoped `Client` callers strictly to their DB-verified `AssignedClientId` with `Billing.View` / `Clients.View`, rejecting cross-tenant queries and all mutations (`403 Forbidden`).

### R02 — Lifecycle & Reference Integrity
- **Files:** [`TaxJurisdictionFeatures.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/TaxMasters/TaxJurisdictionFeatures.cs), [`TaxRateRuleFeatures.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/TaxMasters/TaxRateRuleFeatures.cs), [`ClientTaxProfileFeatures.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Features/TaxMasters/ClientTaxProfileFeatures.cs)
- **Changes:**
  - Revalidated active parent references (`CountryProfile`, `CurrencyMaster`, `AdministrativeDivision`, `TaxJurisdiction`, `LegalEntity`, `Client`) during reactivation (`UpdateStatus` when `IsActive = true`).
  - Blocked `TaxJurisdiction.CountryCode` changes in `UpdateTaxJurisdictionCommandHandler` whenever dependent non-deleted `TaxRateRule` or `ClientTaxProfile` records exist (`422 UnprocessableEntity`).
  - Serialized parent lifecycle mutations and child creation/update/activation on `TaxJurisdictionId` using transaction-scoped `AcquireScopedIdempotencyLockAsync("TAX_JURISDICTION_LIFECYCLE", jurisdictionId, "LOCK")` inside `ExecuteInTransactionAsync(...)` (with deterministic lock ordering when a rule/profile moves between jurisdictions).

### R03 — Concurrent Conflicts & Configuration Consistency
- **Files:**
  - [`TaxJurisdictionConfiguration.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/TaxJurisdictionConfiguration.cs), [`TaxRateRuleConfiguration.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/TaxRateRuleConfiguration.cs), [`ClientTaxProfileConfiguration.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/ClientTaxProfileConfiguration.cs): Added `.IsConcurrencyToken()` on `ConfigRevision` for atomic optimistic concurrency.
  - [`ExceptionHandlingMiddleware.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Middleware/ExceptionHandlingMiddleware.cs#L96-L108): Translated PostgreSQL `DbUpdateException` (`23P01` / `23505`) for `ex_tax_rate_rules_active_no_overlap`, `ex_client_tax_profiles_active_no_overlap`, `ix_tax_jurisdictions_jurisdiction_code`, and `ix_tax_rate_rules_tax_jurisdiction_id_rule_code` to `409 Conflict` (`TAX_MASTER_CONFLICT`).
  - [`ConfigurationScopeMapper.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/ConfigurationScopeMapper.cs#L147-L160): Invalidated both original and destination `Country` scopes when `TaxRateRule.TaxJurisdictionId` changes.

---

## 2. Verification Results

- **Targeted `.NET` Tests ([Mdm31FinancialAndTaxMastersTests.cs](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm31FinancialAndTaxMastersTests.cs)):** `2 / 2` passed locally (`17s`), covering revoked Staff (`403`), facility-scoped Staff cross-client rejection (`403`), conflicting `X-Tenant-Id` / `X-Facility-Id` headers (`400`), jurisdiction country-change protection (`422`), stale `ExpectedConfigRevision` (`409`), and dual-country `ConfigurationScopeEpoch` / outbox invalidation on rule jurisdiction move.
- **CI Run [#47051260562](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47051260562) (`2f933abbba39b0bd9f886f91814f43c08ed2ef57`):**
  - **`.NET Unit & Security Regression Tests`:** `1,542 / 1,542` passed (`0` failed, `0` skipped, `1m 1s`).
  - **`rollback-retry` (`Phase73PostgresCheck`):** `PG-1`–`PG-118` passed, including [`Mdm31PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm31PostgresCheck.cs) (`PG-118`) verifying `Barrier(2)` concurrent overlapping `TaxRateRule` creation (`[201, 409]`, `0` HTTP `500`s) and raw `23P01` exclusion constraints on live PostgreSQL 16.
  - **`MDM-2.6 Live Backend Playwright E2E`:** `2 / 2` passed (`32.4s`).

---

## 3. Acceptance Handoff

All `R01`–`R03` findings are remediated and verified on [CI Run #47051260562](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47051260562) (`2f933abbba39b0bd9f886f91814f43c08ed2ef57`). Submitted for MDM-3.1 acceptance.
