# MDM-3.2-C01 — Final Financial Resolution & Snapshot Correction Report

**Stage:** MDM-3.2-C01 (Final Financial Resolution & Snapshot Correction)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Prior Baseline:** `9ab388db7bf620aa5fed1d2c2ba4e29a1ed4bdc7`  
**Implementation Commit:** `d018967499b380c930eec4c584a22fccfca40cf5`  
**CI Run:** [#47139608678](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47139608678) — `completed / success` (3/3 jobs passed)

---

## 1. Scope & Completed Corrections

### C01-A — Authoritative Issuing Entity Validation
- Updated `BillingRunService` so facility `DefaultLegalEntityId` values are always loaded and validated for every billing group, including requests that supply an explicit `request.LegalEntityId`.
- Explicit request-supplied `LegalEntityId` values can no longer bypass mixed-entity (`MIXED_LEGAL_ENTITY_BILLING_GROUP`) or facility-mismatch (`FACILITY_LEGAL_ENTITY_MISMATCH`) validation.
- Enforced identical validation across both `DryRun` and committed billing execution without redesigning consolidated billing.

### C01-B — Historical Snapshot Provenance & Legacy Compatibility
- Added `Guid? SourceRecordId = null` to `FxConversionResultDto` (`CurrencyFxUomModels.cs`) and populated `SourceRecordId: dbMatch.Id` directly from the selected FX candidate in `FxConversionService`, eliminating separate approximate database lookups.
- Extended `Invoice` (`Invoice.cs`) and `InvoiceConfiguration` (`InvoiceConfiguration.cs`) with immutable snapshot provenance and legacy compatibility fields:
  - `SellerAddressSnapshot`
  - `BuyerLegalNameSnapshot`
  - `BuyerAddressSnapshot`
  - `FxRateRecordId`
  - `FxSourceAuthority`
  - `IsLegacyPreMdm32` (with `MarkAsLegacyPreMdm32()`)
- Added additive EF Core migration `20261203151537_Mdm32C01SnapshotProvenance` adding the six columns on `invoices` and backfilling genuine pre-MDM-3.2 historical records via:
  ```sql
  UPDATE invoices SET is_legacy_pre_mdm32 = TRUE WHERE snapshot_captured_at_utc IS NULL;
  ```
- Updated `FinancialConfigurationResolver` (`IFinancialConfigurationResolver.cs`, `FinancialConfigurationResolver.cs`) to populate immutable seller registered address, buyer legal identity/address, and exact FX provenance metadata (`FxRateRecordId`, `FxSourceAuthority`, `FxEffectiveDateUtc`).
- Updated `InvoiceService.ApproveInvoiceAsync` to require financial snapshots on all non-legacy invoices (`!meta.IsLegacyPreMdm32 && !meta.SnapshotCapturedAtUtc.HasValue`, failing closed with `FINANCIAL_SNAPSHOT_REQUIRED_FOR_APPROVAL`).

### Rollout Assumption & Provenance Review for Intermediate MDM-3.2 Deployments
- Migration `20261203151537_Mdm32C01SnapshotProvenance` backfills `is_legacy_pre_mdm32 = TRUE` for rows where `snapshot_captured_at_utc IS NULL`. That backfill assumes all unsnapshotted invoices present at migration time are genuine pre-MDM-3.2 historical invoices.
- If an environment had an intermediate MDM-3.2 deployment prior to C01 that generated unsnapshotted invoices (for example, draft invoices created during intermediate rollout before C01 tightened snapshot enforcement), those records MUST NOT be treated automatically as genuine historical invoices.
- Before or immediately after applying `20261203151537_Mdm32C01SnapshotProvenance` in such an environment, operators should identify candidate post-MDM-3.2 unsnapshotted records for provenance review (using the intermediate deployment timestamp `<intermediate_mdm32_deploy_utc>`):
  ```sql
  SELECT id, invoice_number, status, created_at, snapshot_captured_at_utc, is_legacy_pre_mdm32
  FROM invoices
  WHERE snapshot_captured_at_utc IS NULL
    AND created_at >= '<intermediate_mdm32_deploy_utc>'
  ORDER BY created_at;
  ```
- Any records identified as post-MDM-3.2 must have `is_legacy_pre_mdm32` reset to `FALSE` and undergo authoritative snapshot capture / provenance remediation prior to approval.

### C01-C — Combined Compliance Predicate Evaluation & Dispatch Quantity Integrity
- Implemented `EvaluateCombinedPredicate` in `FinancialConfigurationResolver` to evaluate `obligation` / `documentType` / `operationType`, `activityCategory`, and `ReferenceMappings.TryParsePredicate` together.
- Enforced applicability evaluation even when an explicit `CompliancePolicyCode` is provided; unsupported or incompatible predicates fail closed with `UNSUPPORTED_COMPLIANCE_PREDICATE` / `INCOMPATIBLE_COMPLIANCE_POLICY_APPLICABILITY`.
- Removed the cumulative `QuantityShipped > 0` fallback in `ShipmentConsolidationService.ConfirmDispatchAsync` when `PackageLine` records are unavailable.

---

## 2. Verification & CI Results

| Check | Scope | Result |
| --- | --- | --- |
| Targeted .NET Unit Tests | `Mdm32FinancialResolutionAndSnapshotsTests \| Mdm31FinancialAndTaxMastersTests \| InvoiceAndAccountsReceivableTests \| Phase5ComprehensiveCommercialBillingAuditTests` | `48/48` passed (`Failed: 0, Passed: 48, Skipped: 0, Total: 48, Duration: 16 s`) |
| PostgreSQL Check Build | `Phase73PostgresCheck` | `0 Warning(s), 0 Error(s)` |
| CI Job `144371154597` | `.NET Unit & Security Regression Tests` (`Warehouse3PL.UnitTests.dll (net10.0)`) | `completed / success` — `Failed: 0, Passed: 1548, Skipped: 0, Total: 1548, Duration: 1 m 29 s` |
| CI Job `144371154719` | `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` | `completed / success` — `2 passed (36.4s)` |
| CI Job `144371153662` | `rollback-retry` (PostgreSQL 16 + Redis 7, including `PG-118` & `PG-119`) | `completed / success` — `[PASS] PG-118` & `[PASS] PG-119` passed |

---

## 3. Repository State & Constraints
- **Implementation SHA:** `d018967499b380c930eec4c584a22fccfca40cf5` on `feature/phase-7-enterprise-frontend`
- **`main` / `origin/main`:** Preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`
- **Scope Discipline:** No financial architecture redesign, no billing API/frontend/CBMS/VCTS/TD-01 changes, and MDM-3.3 was not started.
