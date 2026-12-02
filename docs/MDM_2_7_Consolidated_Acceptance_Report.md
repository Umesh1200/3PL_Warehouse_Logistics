# MDM-2.7 — Consolidated Security, Operational & UI Acceptance Report

- **Branch:** `feature/phase-7-enterprise-frontend`
- **Accepted MDM-2.6 Baseline:** `183c6ca7b5f86e76e08e7a48192cabc2981e3202`
- **Remediation Baseline:** `f716c8d3fc84ed055a2a9704166c3b6c5ed99bbd`
- **Verified Implementation SHA:** `3b81f9e8ec42d91de4ae8739969dcedbc0f5cfed`
- **Verified CI Run:** [GitHub Actions Run #46931294970](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46931294970) (`completed` / `success` across all 3 jobs)
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`
- **New Database Migrations:** None (`0` new migrations; all MDM-2.1–MDM-2.6 accepted migrations preserved)

---

## 1. Executive Summary & Acceptance Scope

MDM-2.7 executed consolidated end-to-end verification across the entire MDM-2 master-data, policy-engine, operational execution, multi-node consistency, concurrency, security isolation, and live-backend UI stack without introducing new database migrations or unrelated feature work.

During MDM-2.7 discovery and F01–F04 remediation, three real production defects were uncovered and fixed without adding database migrations:
1. **`AllocationExecutionService.cs` Execution-Strategy Incompatibility:** `ExecuteOrderAllocationAsync`, `ExecuteOrderDeallocationAsync`, and `ReleaseAllocationAsync` called `_context.BeginTransactionAsync(...)` directly outside `NpgsqlRetryingExecutionStrategy`, failing on live PostgreSQL 16. All three methods were refactored to use `_context.ExecuteInTransactionAsync(...)` with explicit `SaveChangesAsync(...)`.
2. **`SlottingOptimizationController.cs` DI Constructor Ambiguity:** Added `[ActivatorUtilitiesConstructor]` to the primary 5-parameter constructor so ASP.NET Core DI resolves the controller unambiguously.
3. **`PickExecutionService.ConfirmPickAsync` Concurrent Retry Race:** Added transaction-scoped `AcquireScopedIdempotencyLockAsync("PICK_CONFIRM", request.PickTaskId, "CONFIRM")` inside `ExecuteInTransactionAsync(...)` so concurrent pick-confirm retries serialize cleanly and return an idempotent `200 OK` with a single `PickTask` ledger transaction instead of racing on `destStock` insertion.

---

## 2. A01–A10 Traceability Matrix

| Req | Requirement Summary | Exact Test Method / File | Key Assertions | Environment | Observed Result | CI Run & Impl SHA | Remaining Limitations / Scope |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **A01** | Master-data lifecycle & ADR-007 v2 schema integrity across 5 scopes | `Mdm27PostgresCheck.RunCoreAsync` (`PG-115`, `PG-116`) + `PG-1`–`PG-114` (reusable) | Facility/Zone/Location/Profile/Equipment/Client/Supplier/Customer/Item/Barcode/Packaging/Category creation, `/api/v1/schemas` resolution, 5-scope precedence (`Global`, `Country`, `LegalEntity`, `Facility`, `Client`) | Live WebApi + PG 16 + Redis 7 | **Passed** | Run `#46931294970` (`3b81f9e`) | Zero-migration boundary preserved |
| **A02** | All 8 operational policy domains created, resolved, and operationally enforced | `VerifyFacilityOperationalLifecycleAsync` (`PG-115`) in [`Mdm27PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs) | `AllocationPolicy`, `PutawayStrategyRule`, `PickingPolicy`, `SlottingPolicy`, `ProductAffinityPolicy`, `WavePolicy`, `ReplenishmentPolicy` (`MaxForwardPickQty=15`), `CycleCountPolicy` created & `/effective` resolved; `PickingPolicy` wrong-lot rejection; `CycleCountDto.IsBlindCount` & `AppliedPolicyId`; real replenishment (`evaluate -> approve -> complete`) | Live WebApi + PG 16 + Redis 7 | **Passed** (`FAC-KTM1` & `FAC-ORD1`) | Run `#46931294970` (`3b81f9e`) | `SlottingPolicy` & `ProductAffinityPolicy` verified at master/effective-policy level; analytical batch optimization tested in unit suite |
| **A03** | Dual-facility 9-step operational lifecycle & full inventory/ledger/custody reconciliation | `VerifyFacilityOperationalLifecycleAsync` (`PG-115`) + `VerifyAllocationExecutionStrategyAsync` | 9-step flow (`Receive 30u -> Putaway -> Transfer 15u -> Replenish -> Blind Cycle Count -> Allocate 10u -> Wave Release -> RF Pick -> Pack/Label -> Dispatch/BOL`); all 5 `StockOnHand` buckets (`Physical=30, Available=20, Allocated=10, Reserved=0, Damaged=0, OnHold=0`); per-location & per-HU balances; `[Receive, Transfer, Move, Pick, Pack]` + `REPLENISHMENT_TASK` ledger; all 3 `AllocationExecutionService` methods on live PG 16 | Live WebApi + PG 16 + Redis 7 | **Passed** (`FAC-KTM1` & `FAC-ORD1`) | Run `#46931294970` (`3b81f9e`) | `ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` uniqueness without `handling_unit_id` documented as deferred technical debt |
| **A04** | 9-identity real-HTTP security, tenant/facility isolation & negative side-effect invariance | `RealHttp_NineIdentityMatrix_EnforcesPositiveAndNegativeIsolation_WithZeroUnauthorizedSideEffects` in [`Mdm27SecurityAndIsolationMatrixTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Security/Mdm27SecurityAndIsolationMatrixTests.cs) | 9 identities (`SuperAdmin`, `AssignedStaff`, `ReadOnlyStaff`, `UnassignedStaff`, `RevokedStaff`, `ClientAdmin`, `RestrictedClient`, `Driver`, `Unauthenticated`); `GET/POST/PUT/DELETE` + conflicting `X-Tenant-Id`/`X-Facility-Id` headers; operational commands (`allocate`, `release`, `replenishment/evaluate`); zero DB mutations on `WarehouseZones`, `WavePolicies`, `OutboundOrders`, `InventoryTransactions`, `ConfigurationScopeEpochs`, `ConfigurationInvalidationEvents`, `StockOnHand`, `Customer.ConfigRevision` | Real ASP.NET Core `TestServer` + EF Core (`1,540 / 1,540` .NET suite) | **Passed** (`1,540 / 1,540`, `1m 37s` CI / `2m 32s` local) | Run `#46931294970` (`3b81f9e`) | Complements `PG-113` (revoked staff) & `PG-114` (unassigned staff) on live PG 16 |
| **A05** | Multi-node Redis 7 + PG 16 cache/epoch/outbox consistency & ETag rotation | `VerifyMultiNodeConsistencyAsync` (`PG-116`) in [`Mdm27PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs) | Independent L1 caches (`nodeA`, `nodeB`); actual before/after schema ETag rotation (`etagBeforeB` -> `200`, current ETag -> `304`); all 5 scopes (`Global`, `Country`, `LegalEntity`, `Facility`, `Client`); delayed/duplicate/out-of-order outbox events; outbox retry recovery; rollback without epoch/outbox leakage | 2 independent `WebApplication` + `ServiceProvider` instances + PG 16 + Redis 7 | **Passed** | Run `#46931294970` (`3b81f9e`) | Redis `Pub/Sub` + outbox dispatcher verified under single-runner dual-host simulation |
| **A06** | Deterministic concurrency & zero HTTP 500s under synchronized races | `VerifyDeterministicConcurrencyAsync` (`PG-117A/B/C`) in [`Mdm27PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs) | `PG-117A` Wave Release `Barrier(2)` -> 1 winner (`200`), 1 domain loser (`422`), 1 `PickTask`, `ReleasedByUserId`; `PG-117B` Pick Confirm Retry `Barrier(2)` -> `>=1` winner (`200`), `0` 500s, `1` `PickTask` ledger tx; `PG-117C` Shipment Consolidation vs Dispatch `Barrier(2)` -> `0` 500s, consistent state | Live WebApi + PG 16 + Redis 7 | **Passed** | Run `#46931294970` (`3b81f9e`) | Complements previously accepted `PG-16/17/58/75/91/100/101/102/103/107/108/109` |
| **A07** | Frontend unit, contract & mocked E2E regression baseline | `tsc --noEmit && vite build`, `npx vitest run`, `npx playwright test` | TypeScript compilation + Vite bundle (`2,223` modules), `122 / 122` Vitest tests (`14` files), `36 / 36` mocked Playwright E2E + visual audits | Local Node / Chromium | **Passed** (`8.48s` build, `28.47s` Vitest, `2.5m` Playwright) | Post-final-code local (`3b81f9e` touched only `e2e-live/`) | Mocked backend for unit/visual suites; live backend covered by A08 |
| **A08** | Live-backend dual-facility operational browser E2E & responsive checks | [`mdm27-live-ops.spec.ts`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/e2e-live/mdm27-live-ops.spec.ts) + [`mdm26-live-admin.spec.ts`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/e2e-live/mdm26-live-admin.spec.ts) | Explicit `FAC-ORD1` selection -> Receiving (`start -> scan 20u -> complete`) -> Putaway (`generate -> RF confirm`) -> Stock on Hand -> Outbound Order (`create -> allocate -> persisted Allocated`) -> Pick Wave (`generate -> release`) -> Picking RF (`claim`) -> Packing -> Shipment Consolidation (`create Draft`) -> Dispatch Board -> `FAC-KTM-*` switch (`orders-empty` isolation) -> 4-viewport checks | Live WebApi + PG 16 + Redis 7 + Chromium | **Passed** (`2 / 2` in `37.8s`: `mdm26` `20.3s`, `mdm27` `15.3s`) | Run `#46931294970` (`3b81f9e`) | Visual screenshots uploaded to CI artifacts (`mdm26-live-e2e-artifacts`) |
| **A09** | Cold vs warm schema latency & EF SQL query-count telemetry | `EfQueryCounter` + `Stopwatch` in `VerifyFacilityOperationalLifecycleAsync` (`PG-115`) | `FAC-KTM1`: `SchemaCold=40ms(0q)`, `SchemaWarmAvg=6.6ms(0q)`, `AllocMs=343`, `WaveMs=238`, `RepEvalMs=233`, `TotalMs=6411`; `FAC-ORD1`: `SchemaCold=8ms(0q)`, `SchemaWarmAvg=6ms(0q)`, `AllocMs=30`, `WaveMs=19`, `RepEvalMs=26`, `TotalMs=977` | Live WebApi + PG 16 + Redis 7 | **Passed** | Run `#46931294970` (`3b81f9e`) | `0q` on `/schemas` reflects L1/Redis cache hit warmed during startup/prior requests; single-runner CI timing |
| **A10** | Repository hygiene, zero migrations & traceability documentation | `git diff`, `git ls-remote`, report review | `main` & `origin/main` preserved at `a198f020`; `docs/Phase6_7_8_Discovery.md` & `mapnav/` preserved; zero new migrations; A01–A10 matrix & technical debt documented | Git + CI | **Passed** | Run `#46931294970` (`3b81f9e`) | Formal closure awaits independent acceptance review |

---

## 3. Evidence Classification: Newly Executed vs Previously Accepted

- **Newly Executed MDM-2.7 Evidence (CI Run `#46931294970`, SHA `3b81f9e`):**
  - `Mdm27SecurityAndIsolationMatrixTests` + full `1,540 / 1,540` `.NET` regression suite
  - `PG-115` (dual-facility 9-step lifecycle, 8 policies, replenishment, reconciliation, `AllocationExecutionService` live PG 16 tests, A09 telemetry)
  - `PG-116` (two-node Redis 7 + PG 16 consistency, ETag rotation, 5-scope invalidation, outbox retry, rollback safety)
  - `PG-117` (`PG-117A`, `PG-117B`, `PG-117C` `Barrier(2)` concurrency races)
  - `mdm27-live-ops.spec.ts` (live-backend UI operational E2E across `FAC-ORD1` & `FAC-KTM-*`)
- **Previously Accepted Reusable Evidence (Re-executed & Green on `#46931294970` / Post-Final-Code Local):**
  - `PG-1`–`PG-114` migration rollback/retry & historical PostgreSQL verification suite
  - `mdm26-live-admin.spec.ts` (`20.3s` in `#46931294970`)
  - Local frontend suite: `tsc --noEmit && vite build` (`2,223` modules), `Vitest` (`122 / 122`), Mocked Playwright (`36 / 36`)

---

## 4. Deferred Technical Debt (Zero-Migration Boundary)

- **`ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` Uniqueness Scope:**
  The `stock_on_hand` unique index enforces uniqueness on `(client_id, facility_id, item_id, location_id, lot_id)` without `handling_unit_id`. Consequently, multiple `HandlingUnit` totes/cartons for the same `(client, facility, item, lot)` cannot simultaneously occupy the same `location_id` (even when an older `HandlingUnit` row has `qty = 0`), and a pick tote must reside at a distinct staging/cart location (`CRT-*`) rather than sharing `pickLocId` or `packStationId`. Addressing this requires an additive schema migration to include `handling_unit_id` (or partial/filtered uniqueness) and is explicitly deferred beyond MDM-2.7 under the zero-migration boundary.

---

## 5. Changed Files

### Since Remediation Baseline (`f716c8d3..3b81f9e`)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Picking/PickExecutionService.cs`
- `src/Presentation/Warehouse3PL.WebApi/Controllers/SlottingOptimizationController.cs`
- `src/UI/Nexus3PLFrontend/e2e-live/mdm27-live-ops.spec.ts`
- `tests/Warehouse3PL.UnitTests/Security/Mdm27SecurityAndIsolationMatrixTests.cs`
- `tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs`
- `docs/MDM_2_7_Consolidated_Acceptance_Report.md`
- `docs/MDM_2_Closure_Report.md`

### Full MDM-2.7 Scope Since Accepted MDM-2.6 Baseline (`183c6ca7..HEAD`)
- `.github/workflows/phase73-postgres-verification.yml`
- `docs/MDM_2_7_Consolidated_Acceptance_Specification.md`
- `docs/MDM_2_7_Consolidated_Acceptance_Report.md`
- `docs/MDM_2_Closure_Report.md`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Allocation/AllocationExecutionService.cs`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Picking/PickExecutionService.cs`
- `src/Presentation/Warehouse3PL.WebApi/Controllers/SlottingOptimizationController.cs`
- `src/UI/Nexus3PLFrontend/e2e-live/mdm26-live-admin.spec.ts`
- `src/UI/Nexus3PLFrontend/e2e-live/mdm27-live-ops.spec.ts`
- `tests/Warehouse3PL.UnitTests/Security/Mdm27SecurityAndIsolationMatrixTests.cs`
- `tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs`
- `tests/verification/Phase73PostgresCheck/Program.cs`

---

## 6. Submission for Independent Acceptance Review

All MDM-2.7 F01–F04 remediation items and A01–A10 verification gates are green on [CI Run #46931294970](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46931294970) (`3b81f9e8ec42d91de4ae8739969dcedbc0f5cfed`). MDM-2.7 and MDM-2 are submitted for independent acceptance review and are not self-closed.
