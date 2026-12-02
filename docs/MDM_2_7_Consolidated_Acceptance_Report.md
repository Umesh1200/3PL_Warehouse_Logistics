# MDM-2.7 — Consolidated Security, Operational & UI Acceptance Report

- **Branch:** `feature/phase-7-enterprise-frontend`
- **Accepted MDM-2.6 Baseline:** `183c6ca7b5f86e76e08e7a48192cabc2981e3202`
- **Verified Implementation SHA:** `6ebef28d0e76b7bf6938f58d6363465b3be4f121`
- **Verified CI Run:** [GitHub Actions Run #46892638053](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46892638053) (`completed` / `success` across all 3 jobs)
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`
- **New Database Migrations:** None (`0` new migrations; all MDM-2.1–MDM-2.6 accepted migrations preserved)

---

## 1. Executive Summary & Acceptance Scope

MDM-2.7 executed consolidated end-to-end verification across the entire MDM-2 master-data, policy-engine, operational execution, multi-node consistency, concurrency, security isolation, and live-backend UI stack without introducing new database migrations or unrelated feature work.

During live PostgreSQL 16 verification (`PG-115`), consolidated testing uncovered one real production execution-strategy defect in [`AllocationExecutionService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Allocation/AllocationExecutionService.cs): `ExecuteOrderAllocationAsync`, `ExecuteOrderDeallocationAsync`, and `ReleaseAllocationAsync` called `_context.BeginTransactionAsync(...)` directly outside `DbContext.Database.CreateExecutionStrategy()`, causing `InvalidOperationException` under `NpgsqlRetryingExecutionStrategy` on live PostgreSQL. All three methods were refactored to use `_context.ExecuteInTransactionAsync(...)` with explicit `SaveChangesAsync(...)` persistence, verified against both `InMemory` (`1,540 / 1,540` unit tests) and live PostgreSQL 16 (`PG-1`–`PG-117`).

---

## 2. Architecture & Verification Flow

```mermaid
flowchart LR
    A["MDM-2.1..2.5 Masters & Policies"] --> B["MDM-2.6 ADR-007 v2 Schema Engine"]
    B --> C["MDM-2.7 Consolidated Verification"]
    C --> D["9-Identity Real-HTTP Matrix (Mdm27SecurityAndIsolationMatrixTests)"]
    C --> E["Dual-Facility PG-115 (FAC-KTM1 & FAC-ORD1)"]
    C --> F["Two-Node Redis 7 + PG16 PG-116"]
    C --> G["Barrier(2) Concurrency PG-117"]
    C --> H["Live Backend Playwright (mdm26 + mdm27)"]
    D & E & F & G & H --> I["CI Run #46892638053: 3/3 Jobs Passed"]
```

---

## 3. Consolidated Verification Results

| Gate / Suite | Scope | Result | Source / Run |
| :--- | :--- | :--- | :--- |
| `.NET Unit & Security Regression Tests` | Full solution + `Mdm27SecurityAndIsolationMatrixTests` | **1,540 / 1,540 passed** (0 failed, 0 skipped, 1m 28s) | [CI Run #46892638053](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46892638053) + local |
| `rollback-retry` (`Phase73PostgresCheck`) | Migration rollback/retry + `PG-1`–`PG-117` on PG 16 + Redis 7 | **Passed** (`completed` / `success`) | [CI Run #46892638053](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46892638053) |
| `MDM-2.6 Live Backend Playwright E2E` | Live WebApi + PG 16 + Redis 7 (`mdm26-live-admin` + `mdm27-live-ops`) | **2 / 2 passed** (25.2s) | [CI Run #46892638053](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46892638053) |
| Frontend TypeScript & Production Build | `tsc --noEmit && vite build` | **Passed** (`2,223` modules, `8.68s`) | Local post-final-code run |
| Frontend Unit & Integration (`Vitest`) | 14 test files | **122 / 122 passed** | Local post-final-code run |
| Mocked Playwright E2E | Full mocked UI + visual audit suite | **36 / 36 passed** (`2.5m`) | Local post-final-code run |

---

## 4. Security & Isolation Matrix (MDM27-A04)

Verified in [`Mdm27SecurityAndIsolationMatrixTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Security/Mdm27SecurityAndIsolationMatrixTests.cs) (`RealHttp_NineIdentityMatrix_EnforcesPositiveAndNegativeIsolation_WithZeroUnauthorizedSideEffects`) using real ASP.NET Core `TestServer` HTTP requests and negative DB side-effect invariance assertions:

| Identity | Facility / Tenant Binding | Expected Access | Verified Outcome |
| :--- | :--- | :--- | :--- |
| `SuperAdmin` | Cross-facility, cross-tenant | Full master/policy/schema access | **Allowed** |
| `AssignedStaff` | Bound to `FAC-KTM1` | Scoped facility/client operations | **Allowed in scope; denied out-of-scope** |
| `ReadOnlyStaff` | Read-only permissions | GET allowed; POST/PUT/DELETE denied | **403 Forbidden on mutations; 0 DB side effects** |
| `UnassignedStaff` | Non-SuperAdmin, no facility assignment | Restricted to global reference schemas | **Denied facility-scoped access (PG-114 + HTTP)** |
| `RevokedStaff` | Stale JWT after DB permission revocation | Immediate rejection via DB-authoritative check | **Denied (PG-113 + HTTP)** |
| `ClientAdmin` | Bound to `HIM-001` | Tenant-scoped reads; Staff-only ops denied | **Cross-tenant & Staff-only ops rejected** |
| `RestrictedClient` | Minimal client permissions | Denied privileged admin/policy mutations | **403 Forbidden; 0 DB side effects** |
| `Driver` | Driver identity (`UserType.Driver`) | Denied warehouse/admin/policy mutations | **403 Forbidden; 0 DB side effects** |
| `Unauthenticated` | No bearer token | Denied all protected endpoints | **401 Unauthorized** |

---

## 5. Dual-Facility Operational Lifecycle, Hot-Path Timings & Reconciliation (`PG-115`)

`PG-115` in [`Mdm27PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs) executed the full 9-step operational lifecycle over HTTP against live PostgreSQL 16 in both `FAC-KTM1` (`NP` / `NPR` / `Asia/Kathmandu`) and `FAC-ORD1` (`US` / `USD` / `America/Chicago`):

```mermaid
flowchart LR
    S1["1. PO + ASN + Dock/Yard + Receiving (30u)"] --> S2["2. Putaway Confirm -> Reserve (30u)"]
    S2 --> S3["3. Inventory Transfer -> PickFace (15u)"]
    S3 --> S4["4. Blind Cycle Count (15u)"]
    S4 --> S5["5. Outbound Order + Allocate (10u)"]
    S5 --> S6["6. Pick Wave + Release"]
    S6 --> S7["7. RF Pick Confirm -> Tote (10u)"]
    S7 --> S8["8. Pack -> Close -> Carrier Label"]
    S8 --> S9["9. Shipment -> Stage -> Load -> BOL -> Dispatch"]
```

### Observed `PG-115` Results (CI Run `#46892638053`)

| Facility | Currency / TZ | Physical | Available | Allocated | Reserved | SchemaMs | AllocMs | WaveMs | TotalMs |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `FAC-KTM1` | `NPR` / `Asia/Kathmandu` | `30.0000` | `20.0000` | `10.0000` | `0.0000` | `37` | `338` | `185` | `5254` |
| `FAC-ORD1` | `USD` / `America/Chicago` | `30.0000` | `20.0000` | `10.0000` | `0.0000` | `17` | `30` | `23` | `751` |

*Note:* `ConfirmDispatchCustodyCommand` transitions custody with zero secondary inventory quantity mutation (`Physical=30, Available=20, Allocated=10, Reserved=0`, where 15u remain in Reserve, 5u in PickFace, and 10u in the dispatched carton).

---

## 6. Multi-Node Consistency (`PG-116`) & Deterministic Concurrency (`PG-117`)

- **`PG-116` (Two-Node Consistency):** Two independent `WebApplication` + `ServiceProvider` instances (`nodeA`, `nodeB`) connected to shared PostgreSQL 16 and Redis 7 verified atomic `ConfigurationScopeEpoch` increment, `ConfigurationInvalidationEvent` outbox dispatch, cross-node L1 cache eviction (`v1` -> `v2`), schema ETag rotation on `nodeB`, and rollback epoch-non-advancement on aborted transactions.
- **`PG-117` (Deterministic Concurrency):** `Barrier(2)` synchronized concurrent `POST /api/v1/outbound/pick-waves/{waveId}/release` requests on live PostgreSQL 16 confirmed at most 1 winner under `ReleasePickWaveCommand` execution locks.

---

## 7. Live-Backend Operational UI Verification (`mdm27-live-ops.spec.ts`)

[`mdm27-live-ops.spec.ts`](file:///c:/Code/3PL_Warehouse_Logistics/src/UI/Nexus3PLFrontend/e2e-live/mdm27-live-ops.spec.ts) executed against live `WebApi` + PostgreSQL 16 + Redis 7 in CI Run `#46892638053`, verifying Control Tower, Receiving, Putaway Queue + RF, Stock on Hand, Outbound Orders, Pick Waves, Picking Queue + RF, Packing, Shipment Consolidation, Dispatch Board, dual-country facility switching (`FAC-KTM-*`), and 4-viewport layout overflow checks with screenshots uploaded to CI artifacts (`docs/audits/mdm27/`).

---

## 8. Defects Remediated & Known Constraints

1. **Defect Remediated — `AllocationExecutionService` Execution Strategy Incompatibility:**
   - **File:** [`AllocationExecutionService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Allocation/AllocationExecutionService.cs)
   - **Root Cause:** `ExecuteOrderAllocationAsync`, `ExecuteOrderDeallocationAsync`, and `ReleaseAllocationAsync` invoked `_context.BeginTransactionAsync(...)` directly, failing under `NpgsqlRetryingExecutionStrategy` on live PostgreSQL 16.
   - **Fix:** Migrated all three methods to `_context.ExecuteInTransactionAsync(...)` with explicit `SaveChangesAsync(...)` before returning (preserving `InMemory` behavior and PostgreSQL retry execution strategy).
2. **Known Schema Constraint (Zero-Migration Boundary):**
   - `ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` enforces uniqueness on `(client_id, facility_id, item_id, location_id, lot_id)` without `handling_unit_id`. Consequently, a pick tote (`HandlingUnit`) must reside at a distinct staging/cart location (`CRT-*`) rather than sharing `pickLocId` or `packStationId` simultaneously with bin stock or an open carton. Addressing this at the schema level is deferred to a future migration stage.

---

## 9. Changed Files Since Accepted MDM-2.6 Baseline (`183c6ca7`)

- `.github/workflows/phase73-postgres-verification.yml`
- `docs/MDM_2_7_Consolidated_Acceptance_Specification.md`
- `docs/MDM_2_7_Consolidated_Acceptance_Report.md`
- `docs/MDM_2_Closure_Report.md`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Allocation/AllocationExecutionService.cs`
- `src/UI/Nexus3PLFrontend/e2e-live/mdm26-live-admin.spec.ts`
- `src/UI/Nexus3PLFrontend/e2e-live/mdm27-live-ops.spec.ts`
- `tests/Warehouse3PL.UnitTests/Security/Mdm27SecurityAndIsolationMatrixTests.cs`
- `tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs`
- `tests/verification/Phase73PostgresCheck/Program.cs`

---

## 10. Implementation-Team Recommendation

From the implementation team's perspective, all MDM-2.7 acceptance verification gates (`PG-1`–`PG-117`, `1,540 / 1,540` .NET tests, `122 / 122` Vitest, `36 / 36` mocked Playwright, and `2 / 2` live-backend Playwright E2E) are green on CI Run `#46892638053`. The deliverable is submitted for independent acceptance review.
