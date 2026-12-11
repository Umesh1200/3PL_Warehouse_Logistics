# Phase 7.5.1A — Consolidated Security Acceptance Remediation Report (P751A-F01–F06)

**Status:** Formally Accepted & Closed (Independent Acceptance Review Passed — Phase 7.5.1B Authorized)  
**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Baseline:** Implementation `00243eda3324632078b2911263da5c6b5eff785c` / Docs `5436448eab40b4a1666ddda2559a64806a15e262` (CI #453)  
**Final CI-Verified Implementation SHA:** `539659374f22e2d84043265b32fc01011e6e9694` (superseding `9f97a262674600c063846c85227066f9abfcc8a6`)  
**GitHub Actions CI:** Workflow **#458**, Run `48781483797`, Attempt `1` — **3/3 jobs PASSED**  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4` (unchanged)  
**New EF Core Migrations:** `0`  
**External Production Integration Gates (D2/D5):** Disabled / preserved unchanged  

---

## 1. Consolidated Finding-by-Finding Closure Matrix

### P751A-F01 — Workforce Authorized Facility Scope Propagation
- **Original Defect:** `GetWorkerProductivityAsync`, `GetWorkerTaskExecutionLogsAsync`, and `GetWorkerIdleIntervalsAsync` queried all rows for `workerUserId` across all facilities and only validated `records[0].FacilityId` / `logs[0].FacilityId` / `idles[0].FacilityId` after materialization, using stale JWT `_currentUser.FacilityId` instead of DB-authoritative `AuthorizedAnalyticsScope`. Workers with multi-facility history leaked foreign-facility records whenever the first row belonged to the authorized facility.
- **Corrected Implementation:**
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IAnalyticsQueryService.cs` — Propagated `AuthorizedAnalyticsScope? authorizedScope = null` into `GetWorkerProductivityAsync`, `GetFacilityWorkforceSummaryAsync`, `GetWorkerTaskExecutionLogsAsync`, `GetWorkerIdleIntervalsAsync`, and `GetLaborCostAnalysisAsync`.
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsQueryService.cs` — Added `ResolveWorkforceFacilityFilter` and updated `ValidateWorkforcePrivacy` to authorize upfront using DB-authoritative `AuthorizedAnalyticsScope` and apply SQL `Where` predicates (`allowedFacilities.Contains(r.FacilityId)` or `r.FacilityId == singleFacilityId.Value`) **before** `ToListAsync`. Removed all `records[0]` / `logs[0]` / `idles[0]` post-materialization checks.
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/WorkforceAnalyticsController.cs` — Propagated `authorizedScope: scope` on all workforce read actions.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F01_WorkforceFacilityScope_IsolatesMultiFacilityHistoryInSql_AndIgnoresStaleJwtFacility` (multi-facility history for the same worker across FacA & FacB, stale JWT `facility_id=FacB` ignored, only FacA returned for FacA Staff, both FacA & FacB returned for `MultiFacilityView` Staff).
  - `PG-135.6` on real PostgreSQL 16 (Job `149935670173`): verified multi-facility worker records isolated to DB-authoritative `FacA` even with stale JWT `facility_id=FacB`.

### P751A-F02 — Workforce Wage and Labor-Cost Confidentiality
- **Original Defect:** `WorkerProductivityDto`, `WorkerTaskExecutionLogDto`, `FacilityWorkforceSummaryDto`, and `DepartmentWorkforceDto` exposed non-nullable `decimal` wage and labor-cost fields (`HourlyWageRate`, `TotalLaborCost`, `LaborCostPerUnit`, `LaborCostPerTask`, `CalculatedLaborCost`, `AverageCostPerUnit`) to callers holding only `WorkforceView` or `WorkforceSelfView` without `Permissions.Analytics.WorkforceCostView`.
- **Corrected Implementation:**
  - `src/Core/Warehouse3PL.Application/Common/Models/AnalyticsModels.cs` — Converted restricted monetary fields on `WorkerProductivityDto`, `WorkerTaskExecutionLogDto`, `DepartmentWorkforceDto`, and `FacilityWorkforceSummaryDto` to explicit nullable `decimal?`.
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsQueryService.cs` — Added `CanViewWorkforceCosts(authorizedScope)` enforcing `Permissions.Analytics.WorkforceCostView` (or `SuperAdmin`) independently of `WorkforceView` and `WorkforceSelfView`; emits explicit `null` (never misleading `0m`) when caller lacks `WorkforceCostView`.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F02_WorkforceWageAndCostConfidentiality_RedactsToNullWithoutCostPermission_AndPopulatesWithCostPermission` — Parses actual serialized HTTP JSON payloads confirming `JsonValueKind.Null` for self-view-only and `WorkforceView`-only callers, and exact numeric values for `WorkforceCostView` callers.
  - `PG-135.6` on real PostgreSQL 16: verified `hourlyWageRate` and `totalLaborCost` serialize as JSON `null` for `WorkforceSelfView` callers.

### P751A-F03 — Labor Standard Zone Ownership & Analytics Config Resource Validation
- **Original Defect:** `WorkforceAnalyticsController.CreateOrUpdateStandardProfile` authorized `FacilityId` but persisted arbitrary `ZoneId` values without verifying existence, active/non-deleted status, facility ownership, or global+zone scope validity.
- **Corrected Implementation:**
  - `src/Core/Warehouse3PL.Application/Common/Security/AnalyticsAuthorization.cs` — Added `ValidateZoneOwnershipAsync(zoneId, effectiveFacilityId, ct)` (rejects `Guid.Empty`, rejects `zoneId != null` with `effectiveFacilityId == null` even for SuperAdmin, verifies `WarehouseZone` exists, `!IsDeleted`, `IsActive`, and `zone.FacilityId == effectiveFacilityId`) and `ValidateAbcPolicyScopeAsync(policyId, effectiveFacilityId, effectiveClientId, ct)`.
  - Wired `ValidateZoneOwnershipAsync` across `WorkforceAnalyticsController` (`POST standards`, `GET standards`), `SpaceUtilizationAnalyticsController` (`GET locations`), `SkuVelocityAnalyticsController` (`GET zones`), `InventoryHealthAnalyticsController` (`GET heatmap`, `GET spatial-projection`), and `SlottingOptimizationController` (`POST policies`, `GET active-policy`), and `ValidateAbcPolicyScopeAsync` on `AbcClassificationAnalyticsController.ExecuteBatchCalculation`.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F03_LaborStandardZoneOwnership_RejectsForeignAndGlobalZoneScopes_AcceptsOwnedZone` (`403` on foreign `ZoneB1`, `403` on global+zone scope, `201 Created` on owned `ZoneA1`).
  - `PG-135.6b` on real PostgreSQL 16: verified foreign `ZoneId` rejected (`403`).

### P751A-F04 — Movement-Event Resource Integrity
- **Original Defect:** HTTP `POST /api/v1/analytics/sku-velocity/movement-events` did not validate `ZoneId` ownership/consistency with supplied locations, authoritative `Item.Sku` identity, empty `EventId`, positive `Quantity`, valid `EventType`, whitespace-only `ReferenceNumber`, or outbound-only `IsCanonicalDemand` eligibility.
- **Corrected Implementation:**
  - `src/Core/Warehouse3PL.Application/Common/Security/AnalyticsAuthorization.cs` — Extended `ValidateMovementEventResourcesAsync(ProcessInventoryMovementEventRequest request, CancellationToken ct)` to validate non-empty `EventId`/`FacilityId`/`ClientId`/`ItemId`, `Quantity > 0`, defined `InventoryMovementEventType`, non-whitespace `ReferenceNumber` (external/asynchronous references without local source document rows remain supported per the existing ingestion contract), outbound-only `IsCanonicalDemand` (`OutboundPick`, `OutboundAllocation`, `ShipmentDispatch`), active `Facility`, `Item.ClientId == request.ClientId`, exact case-insensitive trimmed `Item.Sku` match, active `ZoneId` belonging to `FacilityId`, and `SourceLocationId`/`DestinationLocationId` belonging to `FacilityId` and consistent with `ZoneId`.
  - Preserved dedicated `[HasPermission(Permissions.Analytics.SkuVelocityIngest)]` and internal operational ingestion via `IAnalyticsProjectionService`.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F04_MovementEventResourceIntegrity_ValidatesSkuZoneLocationAndDemandContract` (`403` on conflicting SKU, foreign zone, same-facility location/zone mismatch, empty `EventId`; `400` on `IsCanonicalDemand=true` with `InboundReceipt`; `202 Accepted` on valid authoritative request).
  - `PG-135.7` on real PostgreSQL 16: verified conflicting SKU & foreign `ZoneId` rejected (`403`) and valid request accepted (`202`).

### P751A-F05 — Mandatory Fail-Closed Authorization Dependencies
- **Original Defect:** `TransportationAnalyticsAuthorization` accepted an optional `AnalyticsAuthorization? = null` with a legacy InMemory claim-based fallback, and 7 Tier-3 analytics controllers retained nullable `AnalyticsAuthorization?` fields and legacy constructors without authorization dependencies.
- **Corrected Implementation:**
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/TransportationAnalyticsAuthorization.cs` — Removed the optional parameter and the entire legacy claim-based InMemory fallback; `AnalyticsAuthorization` is now a mandatory non-null constructor dependency (`ArgumentNullException.ThrowIfNull`).
  - Removed all legacy constructors and nullable authorization fields across `WorkforceAnalyticsController`, `SpaceUtilizationAnalyticsController`, `InventoryAgingAnalyticsController`, `SkuVelocityAnalyticsController`, `AbcClassificationAnalyticsController`, `InventoryHealthAnalyticsController`, and `SlottingOptimizationController` (mandatory `AnalyticsAuthorization` and `PolicyMasterAuthorization`).
  - Added `tests/Warehouse3PL.UnitTests/Common/AnalyticsTestAuthHelper.cs` and updated all 16 legacy analytics unit test files to seed authoritative DB `User`, `Role`, `RolePermission`, and `UserRole` rows and exercise the real fail-closed authorization path.
- **Regression Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F05_MandatoryFailClosedAuthorizationDependencies_NoOptionalOrLegacyConstructors` — Reflection guard verifying zero optional or legacy constructors across `TransportationAnalyticsAuthorization` and all 8 Tier-3 controllers, plus `ArgumentNullException` on `null!`.

### P751A-F06 — Complete Effective Scope Reconciliation and Downstream Propagation
- **Original Defect:**
  1. `AnalyticsAuthorization` did not detect conflicting `X-Tenant-Id` and `X-Client-Id` headers when `clientId` was omitted, ignored `X-Client-Id` during effective scope resolution, and silently treated malformed GUID headers as `null` (unrestricted).
  2. `MonitoringController` and `MonitoringService` did not authorize persisted `MonitoringRule` / `MonitoringAlert` ownership with `isMutation: true` before mutating rules/alerts, allowing `MultiFacilityView` callers to mutate foreign-facility rules/alerts, and discarded `ResolveAsync` scope on rule creation/update.
  3. Several Tier-3 controller actions passed raw route/body scope parameters rather than the resolved `AuthorizedAnalyticsScope` values.
- **Corrected Implementation:**
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/ICurrentUserContext.cs` & `src/Infrastructure/Warehouse3PL.Infrastructure/Authentication/CurrentUserContext.cs` — Exposed raw `X-Facility-Id`, `X-Tenant-Id`, and `X-Client-Id` header strings so malformed/empty headers are never silently dropped.
  - `src/Core/Warehouse3PL.Application/Common/Security/AnalyticsAuthorization.cs` — Replaced `EnsureHeaderConsistency` with strict `ReconcileScopeHeaders`: rejects malformed/empty GUID headers, rejects conflicting `X-Tenant-Id` vs `X-Client-Id` even when `clientId` is omitted, and resolves `effectiveClient = clientId ?? headerTenant ?? headerClient`.
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/TransportationAnalyticsAuthorization.cs`, `MonitoringService.cs`, and `MonitoringController.cs` — Added `RequireMonitoringRuleAsync` and `RequireMonitoringAlertAsync` projecting `{ Id, ClientId, FacilityId }` without materializing foreign `ITenantEntity` rows, enforcing `404` non-enumeration for cross-tenant Clients and `403` for cross-facility Staff / read-only `MultiFacilityView`, authorizing both existing and proposed scope on `PUT rules/{id}`, and propagating resolved `scope` on `POST rules`.
  - `DecisionIntelligenceController.cs` — Enforced `allowClient: false` and propagated `scope.FacilityId` on `Labor`.
  - Audited all 13 controllers (91 actions / 97 routes) to ensure returned `scope.FacilityId`, `scope.ClientId`, and `AuthorizedAnalyticsScope` are propagated downstream.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F06_HeaderReconciliationAndMonitoringResourceOwnership_EnforcedFailClosed` (`403` on conflicting `X-Tenant-Id`/`X-Client-Id` with omitted `clientId`, `403` on malformed `X-Facility-Id`, `X-Client-Id` propagation verified in response JSON, `403` on cross-facility Monitoring rule/alert mutations even with `MultiFacilityView`, `200 OK` on own-facility mutations).
  - `PG-135.7b` on real PostgreSQL 16: verified conflicting `X-Tenant-Id`/`X-Client-Id` with omitted `clientId` rejected (`403`) and cross-facility Monitoring rule toggle rejected (`403`).

---

## 2. Targeted Final Residual Security Closure (`P751A-F04-R01`, `P751A-F06-R01`, `P751A-F06-R02`)

Following independent review of CI #455 (`9f97a262674600c063846c85227066f9abfcc8a6`), three residual findings were resolved in commits `f24b3a5d80c24a0991aa4c2095335033113b5e9d` and `539659374f22e2d84043265b32fc01011e6e9694`:

### P751A-F04-R01 — Movement-Event Provenance and Relationship Integrity
- **Original Residual Defect:**
  1. `ValidateMovementEventResourcesAsync` did not enforce active `ClientFacilityAccess` and active non-deleted `Client` status independently of caller privilege; because `AuthorizeMutationAsync` returned early for `SuperAdmin`, a `SuperAdmin` could ingest movement events for an inactive, revoked, or nonexistent `(ClientId, FacilityId)` link.
  2. `ValidateMovementEventResourcesAsync` permitted `IsCanonicalDemand = true` on `InventoryMovementEventType.OutboundAllocation`, contradicting `InventoryMovementEventTypeExtensions.IsQualifyingDemand()` (`OutboundPick` or `ShipmentDispatch` only) and `InventoryMovementEventLog.Create`.
  3. Externally supplied HTTP `ReferenceNumber` strings were persisted raw without provenance separation, allowing external HTTP references to look identical to internal operational references and potentially interfere with internal `ShipmentDispatch` lifecycle demand deduplication in `AnalyticsProjectionService.ProcessInventoryMovementEventAsyncCore`.
- **Corrected Implementation:**
  - `src/Core/Warehouse3PL.Application/Common/Security/AnalyticsAuthorization.cs`:
    - Unconditionally invokes `EnsureActiveClientFacilityLinkAsync(request.ClientId, request.FacilityId, ct)` inside `ValidateMovementEventResourcesAsync` for **all** callers including `SuperAdmin`.
    - Rejects `request.UnitCost < 0m` (`400 BadRequest`).
    - Aligns canonical demand validation with `!request.EventType.IsQualifyingDemand()`, rejecting `OutboundAllocation` with `IsCanonicalDemand = true` (`400 BadRequest`).
    - Added `HttpIngestedReferencePrefix = "EXT-HTTP:"` and `NormalizeHttpMovementReferenceNumber(string?)`: validates non-blank, no control characters, and max length (`<= 91` payload chars to fit `HasMaxLength(100)`), preserves `string.Empty` when omitted (preserving `ShipmentDispatch` `canonical = false` semantics), and idempotently namespaces all non-empty HTTP-ingested references with `EXT-HTTP:`.
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/SkuVelocityAnalyticsController.cs`: Passes the normalized provenance-tagged reference from `ValidateMovementEventResourcesAsync` into `IAnalyticsProjectionService.ProcessInventoryMovementEventAsync`.
  - **Provenance & Validation Limitations (Documented):** `POST /api/v1/analytics/sku-velocity/movement-events` intentionally supports external/asynchronous movement-event ingestion without requiring a pre-existing local order/pick/shipment row. Externally supplied references are not cross-checked against local operational order tables; instead, they are strictly namespaced with `EXT-HTTP:` so they can never be misrepresented as verified internal operational evidence or collide with internal operational demand deduplication. Trusted internal projection calls to `IAnalyticsProjectionService.ProcessInventoryMovementEventAsync` and journal replay remain unchanged and preserve unprefixed internal references.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F04_R01_MovementEventProvenanceAndClientFacilityIntegrity_EnforcedIndependentlyOfPrivilege` (`403` for SuperAdmin on nonexistent/revoked `ClientFacilityAccess`; `400` for `OutboundAllocation` + `IsCanonicalDemand=true`, negative `UnitCost`, control chars; `202` persists `EXT-HTTP:SO-9001`, HTTP-to-HTTP `OutboundPick`/`ShipmentDispatch` deduplication preserved, and internal unprefixed `SO-9001` does not collide with `EXT-HTTP:SO-9001`).
  - `PG-135.7c` on real PostgreSQL 16 (Job `149970763001`): verified SuperAdmin inactive `ClientFacilityAccess` rejection (`403`), `OutboundAllocation` canonical-demand rejection (`400`), and persisted `EXT-HTTP:REF-1` provenance prefix.

### P751A-F06-R01 — Effective Client Scope Propagation
- **Original Residual Defect:**
  1. `SkuVelocityAnalyticsController.GetSkuVelocityClassifications`, `SkuVelocityAnalyticsController.GetSkuVelocityMultiWindow`, and `InventoryAgingAnalyticsController.GetLotAgingBreakdown` gated `ValidateItemOwnershipForClientAsync` behind `if (scope.UserType == UserType.Client)`, allowing `Staff` or `SuperAdmin` callers with an effective `ClientId` (from query or `X-Tenant-Id`/`X-Client-Id` headers) to pass a foreign client's `itemId`.
  2. `GetSkuVelocityMultiWindow` and `GetLotAgingBreakdown` did not accept an optional `[FromQuery] Guid? clientId` or propagate `scope.ClientId` into downstream SQL queries (`GetSkuVelocityMultiWindowComparisonAsync` only filtered `SkuVelocityClassificationRecords` by `_currentUser.TenantId` and did not filter `InventoryMovementEventLogs` or `StockOnHand`; `GetLotAgingBreakdownAsync` only filtered by `_currentUser.TenantId`).
- **Corrected Implementation:**
  - `src/Presentation/Warehouse3PL.WebApi/Controllers/SkuVelocityAnalyticsController.cs` & `InventoryAgingAnalyticsController.cs`:
    - Removed `scope.UserType == UserType.Client` guards; now enforce `ValidateItemOwnershipForClientAsync` whenever `scope.ClientId.HasValue` regardless of caller `UserType` (`Staff`, `Client`, or `SuperAdmin`).
    - Added optional `[FromQuery] Guid? clientId = null` to `GetSkuVelocityMultiWindow` and `GetLotAgingBreakdown` and propagated `scope.ClientId` downstream.
    - Verified all adjacent zone-specific endpoints (`SkuVelocityAnalyticsController.GetZoneVelocityProfiles`, `SpaceUtilizationAnalyticsController.GetLocationSpaceUtilization`, `InventoryHealthAnalyticsController.GetWarehouseHeatmap`, `InventoryHealthAnalyticsController.GetSpatialHeatmapProjection`, `SlottingOptimizationController`, `WorkforceAnalyticsController`) already enforce `ValidateZoneOwnershipAsync` unconditionally for all caller types.
  - `src/Core/Warehouse3PL.Application/Common/Interfaces/IAnalyticsQueryService.cs` & `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsQueryService.cs`:
    - Added optional `Guid? clientId = null` to `GetSkuVelocityMultiWindowComparisonAsync` and `GetLotAgingBreakdownAsync` and applied `effectiveClientId = clientId ?? _currentUser.TenantId` in SQL `Where` predicates across `SkuVelocityClassificationRecords`, `InventoryMovementEventLogs`, `StockOnHand`, and `DailyInventoryAgingSnapshots`, while preserving facility-wide queries when `effectiveClientId == null`.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F06_R01_EffectiveClientScopePropagation_EnforcedForStaffAndSuperAdminAcrossVelocityAndAging` (`403` for Staff & SuperAdmin with query/header `Client1` requesting `Client2`'s item on velocity list, multi-window velocity, and lot aging; `200 OK` on matching client and on omitted-client facility-wide queries).
  - `PG-135.7c` on real PostgreSQL 16: verified `X-Client-Id=Client1` requesting `Client2`'s item on multi-window velocity (`403`), `?clientId=Client1` requesting `Client2`'s item on lot aging (`403`), and matching client multi-window (`200 OK`).

### P751A-F06-R02 — ABC Policy and Calculation Scope Compatibility
- **Original Residual Defect:**
  1. `AnalyticsAuthorization.ValidateAbcPolicyScopeAsync` only compared `policy.ClientId` when `effectiveClientId.HasValue`, allowing a client-specific policy (`policy.ClientId == ClientA`) to be passed on an unrestricted facility-wide (`effectiveClientId == null`) ABC batch calculation.
  2. `AnalyticsProjectionService.GetEffectiveAbcClassificationPolicyAsync` loaded an explicit `policyId` without verifying facility/client compatibility at the service boundary, so `CalculateAbcClassificationBatchAsyncCore` could apply Client A's policy across Client B's inventory.
- **Corrected Implementation:**
  - `src/Core/Warehouse3PL.Application/Common/Security/AnalyticsAuthorization.cs` (`ValidateAbcPolicyScopeAsync`): Rejects any client-specific `AbcClassificationPolicy` (`policy.ClientId.HasValue`) whenever `!effectiveClientId.HasValue` (facility-wide / null-client run) OR `policy.ClientId.Value != effectiveClientId.Value` (`403 Forbidden`). Preserves global (`FacilityId=null, ClientId=null`), facility-wide (`ClientId=null`), and matching client-specific policies.
  - `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Analytics/AnalyticsProjectionService.cs`:
    - Added matching defense-in-depth facility and client scope enforcement in `GetEffectiveAbcClassificationPolicyAsync` when `policyId` is supplied (throws `ForbiddenException` on foreign facility or incompatible/null client scope).
    - Added explicit SQL `ClientId == clientId.Value` filters to `movementLogs`, `stockRecords`, and `recentSnapshots` queries in `CalculateAbcClassificationBatchAsyncCore` when `clientId.HasValue`. Confirmed `AllocateScopeVersionWithRetryAsync` scopes `AbcClassificationScopeVersions` by `(FacilityId, ClientId, Criteria, ObservationWindow)`.
- **Regression & PostgreSQL Evidence:**
  - `Phase751ARemediationSecurityTests.P751A_F06_R02_AbcPolicyAndCalculationScopeCompatibility_RejectsClientSpecificPolicyOnFacilityWideRun` (`403` for Staff & SuperAdmin applying `Client1` policy with `ClientId=null` or `ClientId=Client2`; direct service call throws `ForbiddenException`; `200 OK` on matching `Client1` with persisted records verified strictly `Client1` and zero `Client2` items; `200 OK` on facility-wide and global policies with `ClientId=null`).
  - `PG-135.7c` on real PostgreSQL 16: verified `Client1`-specific ABC policy rejected on `ClientId=null` (`403`) and `ClientId=Client2` (`403`), and accepted on `ClientId=Client1` (`200 OK`).

---

## 3. Verification & CI Evidence

### GitHub Actions CI — Workflow `#458` (Run `48781483797`, Attempt `1`)
- **Verified Implementation SHA:** `539659374f22e2d84043265b32fc01011e6e9694`
- **Overall Conclusion:** `success` (3/3 jobs passed on attempt 1)
  - `.NET Unit & Security Regression Tests` (Job `149970762996`): **PASS** (`1,648 / 1,648`, 0 failed, 0 skipped; +3 new residual tests over `1,645` baseline)
  - `rollback-retry` (Job `149970763001`): **PASS** (`PG-1` through `PG-135`, including `PG-135.1`–`PG-135.9`, `PG-135.6b`, `PG-135.7b`, and new `PG-135.7c`)
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (Job `149970762977`): **PASS** (`13 / 13`, live Control Tower compatibility preserved)

### Local Verification
- `.NET Unit & Security Regression Suite`: **1,648 / 1,648 passed** (0 failed, 0 skipped)
- `Phase73PostgresCheck`: Build succeeded with **0 errors**
- Frontend TypeScript & Vite production build (`npm run build`): **Succeeded** (`tsc --noEmit && vite build`)
- Frontend Vitest suite (`vitest run --maxWorkers=1 --testTimeout=15000`): **141 / 141 passed** (`19 / 19` test files)

---

## 4. Repository Preservation & Stop Gate Status

- **`main` & `origin/main`:** Preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- **User-Owned Local/Untracked Files:** Preserved untouched (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `docs/Phase6_7_8_Discovery.md`, `mapnav/`).
- **Migrations:** Zero new migrations introduced.
- **External Production Gates (D2/D5):** Disabled and unchanged.
- **Advisory-Only Slotting/Relocation Invariants:** Preserved unchanged.
- **Remaining Limitations:** None identified within Phase 7.5.1A scope.
- **Stop Gate:** Execution stopped at the **Phase 7.5.1A Independent Acceptance Gate**. Phase 7.5.1B has not been started.
