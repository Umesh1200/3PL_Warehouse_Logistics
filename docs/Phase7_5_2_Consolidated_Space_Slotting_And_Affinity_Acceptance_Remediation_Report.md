# Phase 7.5.2 — Consolidated Space Utilization, Slotting Optimization & Product Affinity Acceptance Remediation Report (P752-F01–F07)

**Status:** **FORMALLY ACCEPTED AND CLOSED** following independent acceptance review. All identified findings (`P752-F01` through `P752-F07`, `P752-F01-R01`, `P752-F02-R01`, and `P752-F06-R01`) are closed and verified across `.NET`, PostgreSQL 16 (`PG-1–PG-137.9`), Vitest, production build, and live-backend Playwright E2E. Phase 7.5.3 (Workforce Analytics) has been formally authorized.

---

## 1. Repository, Baseline & CI Evidence

| Item | Verified Value |
|---|---|
| **Repository** | `Umesh1200/3PL_Warehouse_Logistics` |
| **Feature Branch** | `feature/phase-7-enterprise-frontend` |
| **Remediation Starting Implementation SHA** | `15f4bd338fdbd00c0a5efbf35c3e3a1b623bf0d4` |
| **Remediation Starting Documentation HEAD** | `e8d7ee9fddc54f2c3b5c5fba088647cb2d900e68` |
| **CI-Verified Implementation SHA** | `7c8a0496efb1d2199d8f4162a02ce8ca4f5f9230` |
| **Additive Migration** | `20261213054822_Phase752_SlottingEconomicProvenanceAndAffinityRuns.cs` (8 nullable provenance columns + `product_affinity_mining_runs` table) |
| **Preserved `main` & `origin/main`** | `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged) |
| **GitHub Actions CI** | **Workflow #490**, **Run `49077461174`**, **Attempt 1** — **3 / 3 jobs passed (`success`)** |

### GitHub Actions CI Job Conclusions (Run `49077461174`)

| Job | Job ID | Conclusion | Verification Summary |
|---|---|---|---|
| `.NET Unit & Security Regression Tests` | `150964643375` | **`success`** | **1,681 / 1,681 passed** (up from 1,675; includes 6 new exact-value `P752_F01..F06` regression suites in `Phase752SpaceSlottingAndAffinityTests.cs`) |
| `rollback-retry` (PostgreSQL 16 + Redis 7) | `150964643517` | **`success`** | **PG-1 through PG-137.7 passed**, including rollback-retry migration verification, concurrent overlapping affinity mining under `pg_advisory_xact_lock`, and fail-closed all-revoked client isolation |
| `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` | `150964643556` | **`success`** | **16 / 16 passed**, including all 20 mandatory `P752-F07` multi-country Nepal/NPR + US/USD live-browser workflows |
| **Frontend Build & Vitest (Local Verified)** | — | **`success`** | `tsc --noEmit && vite build`: 0 errors; Vitest: **154 / 154 passed** (`21 / 21` files) |

---

## 2. Finding-by-Finding Remediation Summary (`P752-F01` – `P752-F07`)

### P752-F01 — Authoritative Economic Source Currency

- **Original Defect:** `SlottingEconomicContextResolver.ResolveAsync` relabeled legacy `SlottingPolicy` rows with `CurrencyCode == null` as the facility/client reporting currency (e.g., `NPR` or `EUR`) without FX conversion, skipped `CurrencyMaster` active-currency validation, and did not persist source currency, applied FX rate, FX effective date, or economic cost basis on simulation batches/recommendations.
- **Exact Corrected Source Files & Methods:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/SlottingEconomicContextResolver.cs` (`ResolveAsync`, `IsCurrencyActiveInMasterAsync`, `ResolvedSlottingEconomicContext`)
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/SlottingPolicy.cs` (`HasExplicitEconomicRates`)
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/SlottingRecommendationBatch.cs` & `SlottingRecommendation.cs` (`SourceCurrencyCode`, `AppliedFxRate`, `FxRateEffectiveDateUtc`, `EconomicCostBasis`)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/SlottingOptimizationService.cs` (`CreatePolicyAsync`, `SimulateSlottingRecommendationsAsync`, `MapBatchToDto`)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/RelocationRecommendationService.cs` (`PrioritizeRelocationsAsync`, `GetPrioritizedPlanAsync`, `GetBatchesForFacilityAsync`, `InspectRecommendationAsync`)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261213054822_Phase752_SlottingEconomicProvenanceAndAffinityRuns.cs`
- **Calculation & Provenance Semantics:**
  - `SourceCurrencyCode` (configured on `SlottingPolicy`) is strictly separated from effective `CurrencyCode` (target reporting currency resolved via `Client → Facility → LegalEntity → CountryProfile → Policy`).
  - Legacy/unconfigured policies with `CurrencyCode == null` fail closed with `Status = "UnavailableUnknownPolicyCurrency"` and `IsEconomicEvaluationAvailable = false` — legacy numerical defaults are never relabeled as `NPR`, `EUR`, or `USD`.
  - Explicitly configured currencies are validated against active `CurrencyMaster` (`dbContext.Currencies` where `IsActive == true`), returning `UnavailableInvalidCurrency` on read or `ValidationException` on `CreatePolicyAsync`.
  - Cross-currency conversion requires an active, effective-dated `FxRateApprovalStatus.VerifiedApproved` `FxRateRecord`; missing approved FX fails closed with `UnavailableFxRate`.
  - Persisted batches and recommendations store `SourceCurrencyCode`, `CurrencyCode`, `AppliedFxRate`, `FxRateEffectiveDateUtc`, and `EconomicCostBasis` without retroactively redenominating historical records.
- **Regression Evidence:** `P752_F01_AuthoritativeEconomicSourceCurrency_RejectsLegacyNullRelabeling_ValidatesCurrencyMaster_AndSupportsEurAndFx` verifies legacy `NULL` policy in `NPR` facility (`UnavailableUnknownPolicyCurrency`), inactive `"XXX"` (`UnavailableInvalidCurrency`), explicit `NPR` (`550 NPR`), missing FX (`UnavailableFxRate`), `USD → NPR` via `VerifiedApproved` FX (`25 × 134.50 = 3362.50 NPR`), and third-country `DE / EUR` (`28 EUR`).

---

### P752-F02 — Remove Unsupported Economic Fallback Behavior

- **Original Defect:** Hardcoded USD fallbacks (`25`, `30`, `50`, `100`, `8.50`, `0.10`, `5.00`, `15.00`) existed in `SlottingEconomicContextResolver` (including `MaxAcceptableDisruptionCostUsd = 30.0m` in the DTO adapter), `SlottingOptimizationService` (`CalculateEconomicSavings`, `GenerateSuitabilityMatrixAsync`, `SimulateSlottingRecommendationsAsync`, `GetActivePolicyForFacilityAsync`), and `RelocationRecommendationService` (`CalculateTransparentEconomics`, `CalculatePriorityScore`, `PrioritizeRelocationsAsync`, `GetPrioritizedPlanAsync`, `InspectRecommendationAsync`).
- **Exact Corrected Source Files & Methods:**
  - `SlottingEconomicContextResolver.cs` (both `ResolveAsync` overloads)
  - `SlottingOptimizationService.cs` (`GetActivePolicyForFacilityAsync`, `GenerateSuitabilityMatrixAsync`, `SimulateSlottingRecommendationsAsync`, `CalculateEconomicSavings`, `MapPolicyToDto`)
  - `RelocationRecommendationService.cs` (`CalculateTransparentEconomics`, `CalculatePriorityScore`, `PrioritizeRelocationsAsync`, `GetPrioritizedPlanAsync`, `InspectRecommendationAsync`)
  - `AnalyticsModels.cs` (`SlottingPolicyDto` now carries `MaxAcceptableDisruptionCostUsd`, `UseTotalRelocationCostForDisruptionPenalty`, `HasExplicitEconomicRates` with zero hardcoded monetary defaults)
- **Calculation & Scoring Contract:**
  - Unconfigured synthetic fallback policies carry `CurrencyCode = null`, `HasExplicitEconomicRates = false`, `EconomicCostBasis = "UnavailableUnconfiguredPolicy"`, and zeroed monetary parameters.
  - Explicit configured `0m` values (e.g., `HandlingCostPerUnit = 0`, `BaseDisruptionCost = 0`, `GoldenZoneOpportunityGain = 0`) are preserved as valid zeros when `LaborHourlyRate > 0` and currency is configured.
  - When `IsEconomicEvaluationAvailable == false`, monetary fields return `0m` with explicit `EconomicEvaluationStatus` (`Unavailable*`), monetary hard gates (`MinLaborSavings`, negative-net-benefit gate) are bypassed rather than treating unavailable economics as negative, and priority ranking re-normalizes strictly across non-monetary weights: `((WeightOperationalUrgency * UrgencyScore) + (WeightPlacementSuitability * SuitabilityScore)) / (WeightOperationalUrgency + WeightPlacementSuitability)`.
  - Disruption penalty denominators in `PrioritizeRelocationsAsync`, `GetPrioritizedPlanAsync`, and `InspectRecommendationAsync` use FX-converted effective thresholds (zero raw `*Usd` or hardcoded `100 / 30` fallbacks).
- **Regression Evidence:** `P752_F02_UnsupportedEconomicFallbackRemoved_ExplicitZeroPreserved_AndUnavailableExcludedFromPriority` verifies zero-labor-rate unavailable tuple `(0,0,0,0,0,0)`, preservation of explicit `0m` cost fields, and preservation of custom DTO `MaxAcceptableDisruptionCostUsd = 42.5m`.

---

### P752-F03 — Complete ABC Provenance Consumption

- **Original Defect:** `ResolveAbcProvenance` only checked explicit `UnrankedValuationStatuses`, allowing legacy pre-migration monetary records with `ValuationStatus == null`, `CurrencyCode == null`, or `RankInPortfolio == 0` to be treated as authoritative monetary ABC (defaulting to `ClassC`). Physical fallbacks did not validate ownership, freshness, or observation-window compatibility, and `EvaluateSkuLocationCompatibilityAsync` / `GenerateSuitabilityMatrixAsync` did not populate ABC provenance DTO fields.
- **Exact Corrected Source Files & Methods:**
  - `SlottingEconomicContextResolver.cs` (`ResolveAbcProvenance`, `NormalizeAbcTier`, `ResolvedAbcProvenance`)
  - `SlottingOptimizationService.cs` (`EvaluateSkuLocationCompatibilityAsync`, `GenerateSuitabilityMatrixAsync`, `SimulateSlottingRecommendationsAsync`)
  - `RelocationRecommendationService.cs` (`PrioritizeRelocationsAsync`)
- **Provenance Semantics:**
  - Strict scope filtering rejects records with mismatched `ItemId`, `FacilityId`, `ClientId`, or future-dated clock skew (`> evalTimeUtc + 5m`), ordered deterministically (`CalculatedAtUtc DESC, Version DESC, Id ASC`).
  - Monetary records (`AnnualConsumptionValue`, `WeightedComposite`) are classified as non-authoritative (`IsUnrankedMonetary = true`) whenever `ValuationStatus` is unranked or `null`, `CurrencyCode` is `null`/empty, or `RankInPortfolio <= 0`.
  - Physical fallback requires a fresh (`<= MaxProjectionAgeDays`), same-`ObservationWindow`, ranked (`RankInPortfolio > 0`) physical ABC record (`UnitVelocity`, `PickFrequency`, `OrderLineContribution`) → `ClassificationSource = "PhysicalAbcFallback"`.
  - Operational velocity evidence (`TotalPickTasksCount > 0 || DailyDemandVelocity > 0`) is clearly distinguished from physical ABC (`ClassificationSource = "OperationalVelocityFallback"`, `EffectiveAbcLabel = "Unclassified"`).
  - Without valid physical ABC or velocity evidence, unavailable monetary SKUs return `EffectiveAbcLabel = "Unclassified"` and `ClassificationSource = "UnclassifiedUnavailable"` (never authoritative Class C).
- **Regression Evidence:** `P752_F03_CompleteAbcProvenanceConsumption_RejectsLegacyNullAndIncompatiblePhysicalAlternatives` verifies rejection of legacy NULL monetary records, stale (45d) physical records, wrong-window (`Days30` vs `Days90`) physical records, and foreign-client physical records, while accepting valid fresh same-window owned physical ABC fallback.

---

### P752-F04 — Authoritative Geometric Packing Inputs

- **Original Defect:** `GeometricOccupancyEngine.TryPackItem` substituted `30 × 20 × 20 cm` for items with `<= 0` dimensions; `SlottingOptimizationService` and `RelocationRecommendationService` substituted `120 × 80 × 150 cm` / `100 × 100 × 100 cm` for locations with missing dimensions; and `EvaluateGeometricPackingAsync` silently skipped unmeasured existing physical stock.
- **Exact Corrected Source Files & Methods:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/GeometricOccupancyEngine.cs` (`TryPackItem`, `EvaluatePackingDetailed`)
  - `SlottingOptimizationService.cs` (`EvaluateSkuLocationCompatibilityAsync`, `SimulateSlottingRecommendationsAsync`, `EvaluateGeometricPackingAsync`, `VirtualDestinationState`)
  - `RelocationRecommendationService.cs` (`PrioritizeRelocationsAsync`, `InspectRecommendationAsync`)
- **Geometry Invariants:**
  - `TryPackItem` returns `false` unconditionally when location or item `LengthCm`, `WidthCm`, or `HeightCm` is `<= 0`.
  - Missing item dimensions, missing destination dimensions, or unmeasured existing physical stock in a destination fail closed across compatibility, geometric packing (`IsGeometryAvailable = false, CanFit = false`), and simulation/prioritization (cannot produce an actionable relocation recommendation).
  - `ScopeDisclaimer` explicitly distinguishes modeled 2D planar occupancy from actual physical placement coordinates and preserves all weight, volume, stacking, thermal, and hazmat hard gates.
- **Regression Evidence:** `P752_F04_AuthoritativeGeometricPacking_RejectsMissingDimensionsAndUnmeasuredExistingStock` (exact fit, 90° rotated fit, non-rotatable rejection, insufficient height rejection, zero-dimension rejection, and unmeasured existing stock failure) + `PG-137.3` + `P752-F07` live API checks for fit, oversized rejection, and dimensionless unavailable.

---

### P752-F05 — Fail-Closed Product Affinity Scope Isolation

- **Original Defect:** `GetAffinityPairsPageAsync` and `GetAffinityClustersWithMetaAsync` applied `activeClientIds.Contains(p.ClientId)` only when `activeClientIds.Count > 0`, failing open and returning persisted historical pairs/clusters from revoked clients when no active client-facility relationships remained. Neither reads nor mining verified `Client.Status == Active`, `!Client.IsDeleted`, or `Facility.IsActive`, nor enforced active relationships on explicit `clientId` calls.
- **Exact Corrected Source Files & Methods:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProductAffinityMiningService.cs` (`GetActiveAuthorizedClientIdsAsync`, `ValidateActiveFacilityClientRelationshipAsync`, `GetAffinityPairsPageAsync`, `GetAffinityClustersWithMetaAsync`, `MineAffinityAsync`)
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/ProductAffinityAnalyticsController.cs` (`MineFacilityAffinity`)
- **Authorization & Scope Enforcement:**
  - Active authorized client set joins `ClientFacilityAccesses` (`Status == Active && RevokedAtUtc == null`) with `Clients` (`!IsDeleted && Status == Active`) against an active, non-deleted `Facility`.
  - Facility-wide reads short-circuit fail-closed (0 pairs, 0 clusters) whenever the active authorized client set is empty.
  - Explicit `clientId` reads and mining validate the active business relationship (including for SuperAdmin callers) and throw `ForbiddenException` (HTTP 403) for revoked, inactive, or foreign clients.
  - Order baskets are never combined across clients; Driver and Client roles remain denied (HTTP 403).
- **Regression Evidence:** `P752_F05_ProductAffinity_FailClosedScopeIsolation_AllRevoked_Inactive_AndForeignClient` + PostgreSQL `PG-137.5` & `PG-137.7` (two active clients, one revoked, all revoked → 0 items, explicit revoked → HTTP 403, inactive/suspended client → HTTP 403).

---

### P752-F06 — Affinity Lifecycle, Provenance & Concurrency

- **Original Defect:** Mining had no persisted run-history table, displayed current policy `AlphaFdr` as the historical `AlphaFdr` of persisted pairs, overwrote facility-wide metadata with the last processed client's alpha/window, silently reset invalid `AlphaFdr` to `0.05m`, did not record insufficient-evidence attempts or stale states, and executed pair/cluster replacement without a transaction or PostgreSQL advisory lock.
- **Exact Corrected Source Files & Methods:**
  - `src/Core/Warehouse3PL.Domain/Entities/Analytics/ProductAffinityMiningRun.cs` (new immutable run provenance entity)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/ProductAffinityConfiguration.cs` (`ProductAffinityMiningRunConfiguration`)
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/ProductAffinityMiningService.cs` (`ValidateMiningOverrides`, `ExecuteWithScopeLockAsync`, `BuildRunProvenanceSummaryAsync`, `MineAffinityAsync`, `GetAffinityPairsPageAsync`, `GetAffinityClustersWithMetaAsync`)
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/ProductAffinityAnalyticsController.cs` (`MineFacilityAffinity`)
  - `src/UI/Nexus3PLFrontend/src/services/slottingIntelligenceApi.ts` & `src/UI/Nexus3PLFrontend/src/pages/analytics/Slotting/ProductAffinityClusteringTab.tsx`
- **Lifecycle, Provenance & Concurrency Semantics:**
  - Every mining attempt persists a `ProductAffinityMiningRun` recording `MiningBatchId`, `FacilityId`, `ClientId`, `PolicyId`, `PolicyName`, `PolicyVersion`, `WindowStartUtc`, `WindowEndUtc`, `AnalysisWindowDays`, `EffectiveAlphaFdr`, all support/confidence/lift/cluster thresholds, `TotalQualifyingOrders`, `CandidatePairsEvaluated`, `SignificantPairsCount`, `ClustersFormedCount`, `OutcomeStatus` (`Succeeded` / `InsufficientEvidence` / `Failed`), `OutcomeReason`, `MethodologyNote`, `CalculatedAtUtc`, and `IsPersistedAsActive`.
  - Overlapping mining operations on `(FacilityId, ClientId)` execute atomically inside `CreateExecutionStrategy().ExecuteAsync(...)` with `BeginTransactionAsync` and PostgreSQL `pg_advisory_xact_lock(hashtextextended('affinity_mine:{facilityId}:{clientId}', 0::bigint))`.
  - Insufficient-evidence runs record `OutcomeStatus = "InsufficientEvidence"` with `IsPersistedAsActive = false`, preserving prior successful pairs/clusters as historical/stale evidence (`IsStale = true`, `StaleReason` surfaced in API & UI `affinity-stale-banner`).
  - Policy `AlphaFdr` changes after a persisted run preserve `PersistedAlphaFdr` separately from `ActivePolicyAlphaFdr` and flag `IsStale = true`.
  - Facility-wide reads return independent `ClientRunProvenances` without stamping the last client's alpha/window across heterogeneous clients.
  - Invalid manual parameter overrides (`AlphaFdr <= 0 || >= 0.5`, `AnalysisWindowDays < 1`, `MaxClusterSize < 2`, `WindowStartUtc >= WindowEndUtc`, etc.) throw `ValidationException` (HTTP 400).
- **Regression Evidence:** `P752_F06_ProductAffinity_ExactStats_PersistedRunProvenance_PolicyDrift_InsufficientStale_AndOverrideValidation` (exact Support `0.40`, Confidence `0.80`, Kulczynski `0.80`, Lift `1.60`, BY-FDR cluster, policy drift `0.05 → 0.01`, insufficient-evidence stale preservation, invalid override rejection) + PostgreSQL `PG-137.6` (concurrent overlapping HTTP mining serialized atomically via `pg_advisory_xact_lock`).

---

### P752-F07 — Complete Deterministic Live-Browser Acceptance

- **Original Defect:** `phase752-live-slotting-intelligence.spec.ts` lacked populated US/USD economic assertions, recommendation detail inspection, submit-for-review/approve/reject/cancel lifecycle verification, cancelled-batch rejection, exact affinity metric assertions, insufficient-evidence stale UI verification, and synchronized interception for delayed obsolete-response protection.
- **Exact Corrected File:** `src/UI/Nexus3PLFrontend/e2e-live/phase752-live-slotting-intelligence.spec.ts`
- **All 20 Mandatory Live-Browser Workflows Verified (CI Job `150964643556`, 16/16 passed):**
  1. Populated Nepal space utilization refresh (HTTP 200, `locationsProcessed === 3`, `Asia/Kathmandu`).
  2. Zone table and location inspection (`BK-752-*` detail panel).
  3. 2D geometric packing fit (`canFit === true`) and oversized rejection (`canFit === false`, non-empty `rejectionReason`).
  4. Missing-dimension unavailable behavior (`isGeometryAvailable === false`, `Item LengthCm` reason).
  5. Authorized Nepal/NPR simulation (HTTP 200, `currencyCode === 'NPR'`, `economicEvaluationStatus === 'Evaluated'`, `>= 2` persisted recommendations, `0 ledger mutations`).
  6. Recommendation detail inspection (`recommendation-detail-inspector` displaying NPR breakdown).
  7. Submit-for-review transition (`POST /batches/{id}/submit-review` → HTTP 200).
  8. Approval and rejection lifecycle on persisted recommendations (`POST /batches/{id}/approve-plan` → `approvedCount === 1, rejectedCount === 1, ledgerMutationsOccurred === 0`).
  9. Separate eligible batch cancellation (`POST /batches/{id}/cancel` → HTTP 200).
  10. Rejection of invalid cancelled-batch approval transition (`approve-plan` on cancelled batch → non-2xx).
  11. Advisory-only `StockOnHand` SQL integrity check (`qty_available === 12` at `BK-752-*` after simulation + submit + approve/reject + cancel).
  12. Product Affinity mining with exact statistical assertions (`Support = 0.40`, `ConfidenceAtoB = 0.80`, `ConfidenceBtoA = 0.80`, `KulczynskiMeasure = 0.80`, `Lift = 1.60`).
  13. Significant pair (`SKU-NP-TEA ↔ SKU-NP-SUG`) and co-location cluster table + SVG verification.
  14. Insufficient-evidence recalculation (`minOrderCount: 100`) surfacing `affinity-stale-banner` while preserving historical persisted pair.
  15. Populated US/USD facility (`FAC-ORD1`) simulation with explicit USD policy (`currencyCode === 'USD'`, `economicEvaluationStatus === 'Evaluated'`, distinguishable `SKU-US-FAST-*`) and Nepal ↔ US switching.
  16. Client selection isolation (`Client A` vs `Client B`).
  17. Synchronized delayed obsolete-response protection (awaits `obsoleteInterceptedPromise` inside `page.route` before switching to `Client B`, releases delayed `Client A` response after `Client B` renders, verifies `Client A` SKU cannot repopulate `Client B` view).
  18. Client HTTP 403 on `/mine`, Driver HTTP 403 on `/pairs`, and Driver UI `slotting-intelligence-driver-denied`.
  19. Transient 500 Error/Retry recovery, loading, and empty states.
  20. All 4 tabs verified at `1440×900`, `1024×768`, `768×1024`, and `375×812` with loaded tab content, usable controls, and horizontal overflow `<= 4px`.

---

## 3. Advisory-Only Stock Integrity Evidence

- `SlottingOptimizationService` and `RelocationRecommendationService` never mutate `StockOnHand`, `HandlingUnit`, `InventoryTransaction`, `PickTask`, `OutboundOrder`, or `Location` records during simulation, prioritization, submission, approval, rejection, or cancellation.
- Verified in `.NET` (`SlottingApproval_RejectsCancelledBatch_And_NeverMutatesStockOnHand`, `PopulatedOperationalLedgerInvariance_AuditAcrossEightTables_ConfirmsZeroMutations`), PostgreSQL 16 (`PG-137.4` direct `StockOnHand` check), and Live Playwright E2E (direct `psql` query confirming `qty_available = 12` unchanged after full lifecycle).

---

## 4. Remaining Limitations & Repository Preservation

- **Remaining Limitations:**
  - 2D geometric packing remains a modeled planar surface occupancy evaluation (not a 3D bin-packing or real-time coordinate telemetry system), explicitly disclaimed in API and UI.
  - Legacy pre-migration `SlottingPolicy` records without `CurrencyCode` and historical `SkuVelocityClassificationRecord` rows without `ValuationStatus` remain explicitly marked unavailable rather than being speculatively backfilled.
  - Real external D2/D5 production integration gates remain disabled.
- **Repository Preservation:**
  - `main` and `origin/main` remain untouched at `a198f02090194ce4d59dec2941c89d519757f4b4`.
  - User-owned local and untracked artifacts (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `ProfitabilityIntelligenceController.cs`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`) were preserved untouched.
  - **Phase 7.5.3 and Phase 8 have not been started.**

---

## 5. Final Residual Acceptance Closure (`P752-F01-R01`, `P752-F02-R01` & `P752-F06-R01`)

### Final Residual CI Evidence

| Item | Verified Value |
|---|---|
| **Final Residual Implementation SHA** | `17e9b3a481b0e8e501d62e1a26d06128cee43538` |
| **New Migrations Introduced** | **0** (reuses existing `ProductAffinityMiningRun.IsPersistedAsActive`, `SlottingPolicy.HasExplicitEconomicRates`, and `pg_advisory_xact_lock`) |
| **GitHub Actions CI** | **Workflow #493**, **Run `49082019379`**, **Attempt 1** — **3 / 3 jobs passed (`success`)** |
| `.NET Unit & Security Regression Tests` (`150978966773`) | **`success`** — **1,684 / 1,684 passed** (up from 1,681; adds `P752_F01_R01`, `P752_F02_R01`, `P752_F06_R01` exact regression tests) |
| `rollback-retry` (`150978966525`) | **`success`** — **PG-1 through PG-137.9 passed** on PostgreSQL 16 (adds `PG-137.8` & `PG-137.9`) |
| `MDM-2.6 Live Backend Playwright E2E` (`150978966765`) | **`success`** — **16 / 16 passed** (preserves all 20 Nepal/NPR + US/USD browser workflows) |
| **Frontend Build & Vitest (Local)** | `tsc --noEmit && vite build` 0 errors; Vitest **154 / 154 passed** (`21 / 21` files) |

### Exact Residual Corrections

1. **`P752-F01-R01` — Fail-Closed Currency Reference Validation:**
   - Removed the empty-master bypass (`if (!hasMasterRows) return true`) from `SlottingEconomicContextResolver.IsCurrencyActiveInMasterAsync`.
   - Validation strictly requires valid 3-character uppercase ISO-4217 format AND an active `CurrencyMaster` row (`dbContext.Currencies.AnyAsync(c => c.CurrencyCode == norm && c.IsActive)`). Empty, malformed, unknown, and inactive currency states all fail closed (`false` / `UnavailableInvalidCurrency` / HTTP 400).
   - Seeded authoritative `CurrencyMaster` records in legacy slotting unit test fixtures rather than weakening production validation.
   - Verified in `P752_F01_R01_CurrencyValidation_FailsClosedWhenMasterEmpty_AndRejectsMalformedInactiveUnknown` and PostgreSQL `PG-137.8`.

2. **`P752-F02-R01` — Explicit Economic Rate Configuration Provenance:**
   - Made `MinLaborSavingsUsd` and `LaborHourlyRateUsd` nullable on `CreateSlottingPolicyRequestDto` (zero DTO defaults).
   - Updated `SlottingOptimizationService.CreatePolicyAsync`, `IPolicyMasterService.UpdateSlottingPolicyRequest`, and `PolicyMasterService.UpdateSlottingPolicyAsync` + `MapSlottingDto`:
     - `CurrencyCode` alone never sets `HasExplicitEconomicRates = true`.
     - Requires explicit presence of all economic inputs (`CurrencyCode`, `LaborHourlyRateUsd > 0`, `MinLaborSavingsUsd >= 0`, `HandlingCostPerUnitUsd >= 0`, `HeavyHandlingSurchargePerTierUsd >= 0`, `BaseDisruptionCostUsd >= 0`, `GoldenZoneOpportunityGainUsd >= 0`, `TargetMonthlySavingsUsd > 0`, `MaxAcceptableRelocationCostUsd > 0`, `MaxAcceptableDisruptionCostUsd > 0`), preserving valid explicit `0m` values and rejecting negative or invalid inputs with `ValidationException`.
     - Currency-only or partial configurations persist `HasExplicitEconomicRates = false`, `EconomicCostBasis = "UnavailableIncompleteEconomicRates"`, and `0m` for omitted fields (never legacy `25/30/50/100/8.50/0.10/5/15` initializers).
     - `SlottingEconomicContextResolver.ResolveAsync` treats `HasExplicitEconomicRates == null` as unknown provenance (`UnavailableUnknownEconomicProvenance`), and version updates in `PolicyMasterService.UpdateSlottingPolicyAsync` never silently restore unavailable default economics.
     - Updated `SlottingAnalysisCompatibilityTab.tsx` (`slotting-policy-economics-provenance-badge`) to surface explicit vs. unavailable economic rate configuration state clearly.
   - Verified in `P752_F02_R01_ExplicitEconomicRateProvenance_CurrencyOnly_Partial_Complete_ExplicitZero_LegacyNull_AndVersionEdits`, PostgreSQL `PG-137.8`, and Live Playwright E2E.

3. **`P752-F06-R01` — Authoritative Affinity Publication Identity, Concurrency Fencing & Failure Lifecycle:**
   - Updated `ProductAffinityMiningService.MineAffinityAsync` and `BuildRunProvenanceSummaryAsync`:
     - Enforces strictly **one** authoritative active published run (`IsPersistedAsActive == true`) per `(FacilityId, ClientId)` scope by flipping prior active runs to `false` atomically inside `CreateExecutionStrategy().ExecuteAsync(...)` + `BeginTransactionAsync` + `pg_advisory_xact_lock(hashtextextended('affinity_mine:{facilityId}:{clientId}', 0::bigint))`.
     - Revalidates active facility/client relationship (`ValidateActiveFacilityClientRelationshipAsync`) right at the protected publication boundary so mid-flight access revocation blocks unauthorized publication with `ForbiddenException`.
     - Enforces deterministic out-of-order publication fencing: if an earlier-evaluated calculation (`evalTime < currentActive.CalculatedAtUtc`) arrives after a newer published run, it records an immutable `OutcomeStatus = "SupersededObsolete"` (`IsPersistedAsActive = false`) audit row and never overwrites newer pairs, clusters, or active run provenance.
     - Records genuine runtime execution failures (excluding `ValidationException`, `ForbiddenException`, and `OperationCanceledException`) as `OutcomeStatus = "Failed"` (`IsPersistedAsActive = false`) while preserving prior published pairs/clusters as historical/stale (`IsStale = true`).
     - Selects published provenance strictly by `IsPersistedAsActive == true` (never inferred solely by timestamp) while ignoring `SupersededObsolete` when computing latest valid attempt status.
   - Verified in `P752_F06_R01_AuthoritativeAffinityPublication_OutOfOrderFencing_MidFlightRevocation_AndFailureLifecycle` and real PostgreSQL `PG-137.9` (two independent `ApplicationDbContext` instances with deterministic out-of-order coordination, single active run, `MiningBatchId` consistency across pairs/clusters, and `Failed` stale preservation).

---

## 6. Formal Acceptance & Closure Record

- **Formal Decision:** **ACCEPTED AND CLOSED** (independent acceptance review).
- **Closed Findings:** `P752-F01`, `P752-F02`, `P752-F03`, `P752-F04`, `P752-F05`, `P752-F06`, `P752-F07`, `P752-F01-R01`, `P752-F02-R01`, and `P752-F06-R01`.
- **Accepted Implementation SHA:** `17e9b3a481b0e8e501d62e1a26d06128cee43538`
- **Accepted Documentation Baseline:** `c28ec83db19c0519bb1a00f39d3cf7652f39b06e`
- **Verified CI Evidence:** Workflow **#493**, Run **`49082019379`**, Attempt 1 — 3/3 jobs passed (`.NET` `1,684/1,684`, PostgreSQL `PG-1` through `PG-137.9`, Live Backend Playwright `16/16`; local Vitest `154/154`).
- **Preserved Invariants:** Accepted economic provenance, authoritative geometry, advisory-only relocation semantics, active-client affinity isolation, and deterministic mining publication fencing remain locked and preserved.
- **Next Authorized Stage:** **Phase 7.5.3 — Workforce Analytics**.
