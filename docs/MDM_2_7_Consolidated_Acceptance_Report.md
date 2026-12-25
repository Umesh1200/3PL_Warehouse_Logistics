# MDM-2.7 — Consolidated Security, Operational & UI Acceptance Report

- **Status:** **ACCEPTED & CLOSED**
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Accepted MDM-2.6 Baseline:** `183c6ca7b5f86e76e08e7a48192cabc2981e3202`
- **Remediation Baseline (MDM-2.7-C01):** `be76bbe605a2fc701a39c63f75a6e164424fee97`
- **Verified Implementation SHA:** `e92353450f72646497d0ac4a254886576bfd8257`
- **Documentation Baseline:** `b3c3287219c6fe592d7cc4c837d29ac6157980e8`
- **Verified CI Run:** [GitHub Actions Run #47039899133](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47039899133) (`completed` / `success` across all 3 jobs)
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
| **A01** | Master-data lifecycle & ADR-007 v2 schema integrity across 5 scopes | `Mdm27PostgresCheck.RunCoreAsync` (`PG-115`, `PG-116`) + `PG-1`–`PG-114` (reusable) | Facility/Zone/Location/Profile/Equipment/Client/Supplier/Customer/Item/Barcode/Packaging/Category creation, `/api/v1/schemas` resolution, 5-scope precedence (`Global`, `Country`, `LegalEntity`, `Facility`, `Client`) | Live WebApi + PG 16 + Redis 7 | **Passed** | Run `#47039899133` (`e923534`) | Zero-migration boundary preserved |
| **A02** | All 8 operational policy domains created, resolved, and operationally enforced | `VerifyFacilityOperationalLifecycleAsync` (`PG-115`) in [`Mdm27PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs) | `AllocationPolicy`, `PutawayStrategyRule`, `PickingPolicy`, `SlottingPolicy`, `ProductAffinityPolicy`, `WavePolicy`, `ReplenishmentPolicy` (`MaxForwardPickQty=15`), `CycleCountPolicy` created & `/effective` resolved; `PickingPolicy` wrong-lot rejection; `CycleCountDto.IsBlindCount` & `AppliedPolicyId`; real replenishment (`evaluate -> approve -> complete`) | Live WebApi + PG 16 + Redis 7 | **Passed** (`FAC-KTM1` & `FAC-ORD1`) | Run `#47039899133` (`e923534`) | `SlottingPolicy` & `ProductAffinityPolicy` verified at master/effective-policy level; analytical batch optimization tested in unit suite |
| **A03** | Dual-facility 9-step operational lifecycle & full inventory/ledger/custody reconciliation | `VerifyFacilityOperationalLifecycleAsync` (`PG-115`) + `VerifyAllocationExecutionStrategyAsync` | 9-step flow (`Receive 30u -> Putaway -> Transfer 15u -> Replenish -> Blind Cycle Count -> Allocate 10u -> Wave Release -> RF Pick -> Pack/Label -> Dispatch/BOL`); all 5 `StockOnHand` buckets (`Physical=30, Available=20, Allocated=10, Reserved=0, Damaged=0, OnHold=0`); per-location & per-HU balances; `[Receive, Transfer, Move, Pick, Pack]` + `REPLENISHMENT_TASK` ledger; all 3 `AllocationExecutionService` methods on live PG 16 | Live WebApi + PG 16 + Redis 7 | **Passed** (`FAC-KTM1` & `FAC-ORD1`) | Run `#47039899133` (`e923534`) | `ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` uniqueness without `handling_unit_id` documented as deferred technical debt |
| **A04** | 9-identity real-HTTP security, tenant/facility isolation & negative side-effect invariance | `RealHttp_NineIdentityMatrix_EnforcesPositiveAndNegativeIsolation_WithZeroUnauthorizedSideEffects` in [`Mdm27SecurityAndIsolationMatrixTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Security/Mdm27SecurityAndIsolationMatrixTests.cs) | 9 identities (`SuperAdmin`, `AssignedStaff`, `ReadOnlyStaff`, `UnassignedStaff`, `RevokedStaff`, `ClientAdmin`, `RestrictedClient`, `Driver`, `Unauthenticated`); `GET/POST/PUT/DELETE` + conflicting `X-Tenant-Id`/`X-Facility-Id` headers; operational commands (`allocate`, `release`, `replenishment/evaluate`); zero DB mutations on `WarehouseZones`, `WavePolicies`, `OutboundOrders`, `InventoryTransactions`, `ConfigurationScopeEpochs`, `ConfigurationInvalidationEvents`, `StockOnHand`, `Customer.ConfigRevision` | Real ASP.NET Core `TestServer` + EF Core (`1,540 / 1,540` .NET suite) | **Passed** (`1,540 / 1,540`, `1m 36s` CI) | Run `#47039899133` (`e923534`) | Complements `PG-113` (revoked staff) & `PG-114` (unassigned staff) on live PG 16 |
| **A05** | Multi-node Redis 7 + PG 16 cache/epoch/outbox consistency & ETag rotation | `VerifyMultiNodeConsistencyAsync` (`PG-116`) in [`Mdm27PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs) | Independent L1 caches (`nodeA`, `nodeB`); actual before/after schema ETag rotation (`etagBeforeB` -> `200`, current ETag -> `304`); all 5 scopes (`Global`, `Country`, `LegalEntity`, `Facility`, `Client`); delayed/duplicate/out-of-order outbox events; outbox retry recovery; rollback without epoch/outbox leakage | 2 independent `WebApplication` + `ServiceProvider` instances + PG 16 + Redis 7 | **Passed** | Run `#47039899133` (`e923534`) | Redis `Pub/Sub` + outbox dispatcher verified under single-runner dual-host simulation |
| **A06** | Deterministic concurrency & zero HTTP 500s under synchronized races | `VerifyDeterministicConcurrencyAsync` (`PG-117A/B/C`) in [`Mdm27PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs) | `PG-117A` Wave Release `Barrier(2)` -> 1 winner (`200`), 1 domain loser (`422`), 1 `PickTask`, `ReleasedByUserId`; `PG-117B` Pick Confirm Retry `Barrier(2)` -> both identical requests return `200`, `0` 500s, `1` `PickTask` ledger tx; `PG-117C` genuinely dispatch-ready shipment (`pkg1` loaded + active BOL) vs active-label `pkg2` `Barrier(2)` -> `Dispatch=200`, `AddPackage=422`, `pkg1` attached + `Dispatched` + `Custody=Confirmed`, `pkg2` unattached | Live WebApi + PG 16 + Redis 7 | **Passed** | Run `#47039899133` (`e923534`) | Under active-BOL dispatch-ready state, `AddPackage` is deterministically rejected (`422`); pre-BOL consolidation races are covered by `ShipmentConsolidationAndDispatchTests` |
| **A07** | Frontend unit, contract & mocked E2E regression baseline | `tsc --noEmit && vite build`, `npx vitest run`, `npx playwright test` | TypeScript compilation + Vite bundle (`2,223` modules), `122 / 122` Vitest tests (`14` files), `36 / 36` mocked Playwright E2E + visual audits | Local Node / Chromium | **Passed** (`8.48s` build, `28.47s` Vitest, `2.5m` Playwright) | Local (`e923534` touched only `Mdm27PostgresCheck.cs`) | Mocked backend for unit/visual suites; live backend covered by A08 |
| **A08** | Live-backend dual-facility operational browser E2E & responsive checks | [`mdm27-live-ops.spec.ts`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/e2e-live/mdm27-live-ops.spec.ts) + [`mdm26-live-admin.spec.ts`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/e2e-live/mdm26-live-admin.spec.ts) | Explicit `FAC-ORD1` selection -> Receiving (`start -> scan 20u -> complete`) -> Putaway (`generate -> RF confirm`) -> Stock on Hand -> Outbound Order (`create -> allocate -> persisted Allocated`) -> Pick Wave (`generate -> release`) -> Picking RF (`claim`) -> Packing -> Shipment Consolidation (`create Draft`) -> Dispatch Board -> `FAC-KTM-*` switch (`orders-empty` isolation) -> 4-viewport checks | Live WebApi + PG 16 + Redis 7 + Chromium | **Passed** (`2 / 2` in `35.6s`: `mdm26` `19.4s`, `mdm27` `14.0s`) | Run `#47039899133` (`e923534`) | Visual screenshots uploaded to CI artifacts (`mdm26-live-e2e-artifacts`) |
| **A09** | Cold vs warm schema latency & EF SQL query-count telemetry | `EfQueryCounter` + `Stopwatch` in `VerifyFacilityOperationalLifecycleAsync` (`PG-115`) | `FAC-KTM1`: `SchemaCold=34ms(0q)`, `SchemaWarmAvg=5.6ms(0q)`, `AllocMs=227`, `WaveMs=168`, `RepEvalMs=149`, `TotalMs=4653`; `FAC-ORD1`: `SchemaCold=5ms(0q)`, `SchemaWarmAvg=4.6ms(0q)`, `AllocMs=25`, `WaveMs=15`, `RepEvalMs=21`, `TotalMs=776` | Live WebApi + PG 16 + Redis 7 | **Passed** | Run `#47039899133` (`e923534`) | `0q` on `/schemas` reflects L1/Redis cache hit warmed during startup/prior requests; single-runner CI timing |
| **A10** | Repository hygiene, zero migrations & traceability documentation | `git diff`, `git ls-remote`, report review | `main` & `origin/main` preserved at `a198f020`; `docs/Phase6_7_8_Discovery.md` & `mapnav/` preserved; zero new migrations; A01–A10 matrix & technical debt documented | Git + CI | **Passed** | Run `#47039899133` (`e923534`) | Accepted & Closed |

---

## 3. Evidence Classification: Newly Executed vs Previously Accepted

- **Newly Executed MDM-2.7 Evidence (CI Run `#47039899133`, SHA `e923534`):**
  - `Mdm27SecurityAndIsolationMatrixTests` + full `1,540 / 1,540` `.NET` regression suite
  - `PG-115` (dual-facility 9-step lifecycle, 8 policies, replenishment, reconciliation, `AllocationExecutionService` live PG 16 tests, A09 telemetry)
  - `PG-116` (two-node Redis 7 + PG 16 consistency, ETag rotation, 5-scope invalidation, outbox retry, rollback safety)
  - `PG-117` (`PG-117A`, `PG-117B`, `PG-117C` `Barrier(2)` concurrency races)
  - `mdm27-live-ops.spec.ts` (live-backend UI operational E2E across `FAC-ORD1` & `FAC-KTM-*`)
- **Previously Accepted Reusable Evidence (Re-executed & Green on `#46931294970` / Post-Final-Code Local):**
  - `PG-1`–`PG-114` migration rollback/retry & historical PostgreSQL verification suite
  - `mdm26-live-admin.spec.ts` (`19.4s` in `#47039899133`)
  - Local frontend suite: `tsc --noEmit && vite build` (`2,223` modules), `Vitest` (`122 / 122`), Mocked Playwright (`36 / 36`)

---

## 4. Deferred Technical Debt (Zero-Migration Boundary)

- **`ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` Uniqueness Scope:**
  The `stock_on_hand` unique index enforces uniqueness on `(client_id, facility_id, item_id, location_id, lot_id)` without `handling_unit_id`. Consequently, multiple `HandlingUnit` totes/cartons for the same `(client, facility, item, lot)` cannot simultaneously occupy the same `location_id` (even when an older `HandlingUnit` row has `qty = 0`), and a pick tote must reside at a distinct staging/cart location (`CRT-*`) rather than sharing `pickLocId` or `packStationId`. Addressing this requires an additive schema migration to include `handling_unit_id` (or partial/filtered uniqueness) and is explicitly deferred beyond MDM-2.7 under the zero-migration boundary.

---

## 5. Changed Files

### Since Remediation Baseline (`be76bbe6..e923534`)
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

## 6. Independent Acceptance Decision & Formal Closure

Independent review accepts **MDM-2.7-C01** and the consolidated **F01–F04** remediation against verified implementation `e92353450f72646497d0ac4a254886576bfd8257` (documentation baseline `b3c3287219c6fe592d7cc4c837d29ac6157980e8`, [CI Run #47039899133](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47039899133) — `3 / 3` jobs passed). With project-owner approval of the documented verification and schema technical debt deferrals (preserved in Section 4 for future stages), **MDM-2.7** is formally **Accepted & Closed**.
