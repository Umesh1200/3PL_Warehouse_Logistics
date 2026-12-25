# MDM-2.7 — Consolidated Security, Operational & UI Acceptance Specification

**Stage:** MDM-2.7 — Consolidated Security, Operational & UI Acceptance  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted MDM-2.6 Baseline:** `183c6ca7b5f86e76e08e7a48192cabc2981e3202` (verified implementation `ebbfa504fc724abbcf5dd79dd6a777222e44c999`, CI [Run #46838180267](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46838180267) and [Run #46839091521](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46839091521))  
**Migrations:** Zero new database migrations authorized; all accepted MDM-0 through MDM-2.6 migrations preserved.

---

## 1. Discovery Summary & Accepted Baseline Inventory

| Layer | Accepted Baseline | Existing Coverage |
|---|---|---|
| `.NET` Unit & `TestServer` Suite | **1,539 / 1,539** passing | Domain invariants, RBAC/Auth, Policy resolvers, Schema Engine v2 (`Mdm26SchemaEngineV2Tests`), Outbox/Caching unit tests |
| Live PostgreSQL 16 + Redis 7 (`Phase73PostgresCheck`) | **`PG-1`–`PG-114`** passing | `Mdm21` (`PG-1`–`36`), `Mdm22` (`PG-37`–`53`), `Mdm23` (`PG-54`–`82`), `Mdm24` (`PG-83`–`91`), `Mdm25` (`PG-92`–`111`), `Mdm26` (`PG-112`–`114`) |
| Frontend Vitest (`npx vitest run`) | **122 / 122** across 14 files | Formatters/BS, RBAC, DynamicForm/List/Page, F01/F02/C01 async scope protection, Operational workstation unit suites |
| Mocked Playwright Chromium | **36 / 36** passing | Accessibility, multi-viewport layout, MDM-2.6 mocked admin UI, RBAC |
| Live-Backend Playwright (`playwright.live.config.ts`) | **1 / 1** passing | `e2e-live/mdm26-live-admin.spec.ts` against live ASP.NET Core + PostgreSQL 16 + Redis 7 |

### Identified Acceptance Gaps Targeted by MDM-2.7 (`A01`–`A10`)
1. **Dual-Country Full End-to-End Operational Lifecycle (`A01`, `A03`, `A07`):** No single live PostgreSQL 16 integration run executes PO → ASN → Receiving → Directed Putaway → Inventory/Replenishment → Cycle-Count → Outbound Order → Allocation → Wave Planning/Release → Directed Picking → Packing → Shipment/BOL → Dispatch in **both** `FAC-KTM1` (`NP`, `NPR`, `Asia/Kathmandu`) and `FAC-ORD1` (`US`, `USD`, `America/Chicago`) with full physical/reserved/held ledger conservation reconciliation.
2. **Consolidated Master-Data Cross-Module Verification (`A02`):** Verify Warehouse, Client/Partner, Item/Catalog, and all 8 Policy domains together under dual-facility fixtures.
3. **Full Real-HTTP 9-Identity RBAC & Side-Effect Isolation Matrix (`A04`):** Exercise all 9 caller profiles (SuperAdmin, Assigned-Facility Staff, Read-Only Staff, Unassigned Staff, Revoked-Permission Staff, ClientAdmin, Restricted Client, Driver, Unauthenticated) across MDM and operational endpoints, verifying zero DB/stock/revision side effects on every rejected mutation.
4. **True Two-Node Multi-Instance Configuration Consistency (`A05`):** Two independent `ServiceProvider` nodes sharing PostgreSQL 16 + Redis 7 with independent L1 `IMemoryCache` instances verifying Global, Country, LegalEntity, Facility, Client, Policy, and Schema ETag propagation, delayed/duplicate/out-of-order events, rollback safety, and outbox retry.
5. **Consolidated Deterministic Concurrency Matrix (`A06`):** `Barrier(2)` races on real PostgreSQL 16 covering hierarchy, stock/replenishment, cycle-count, wave release, picking retry, shipment consolidation vs dispatch, and policy activation.
6. **Live Operational Browser E2E (`A08`):** Unmocked Playwright suite (`e2e-live/mdm27-live-ops.spec.ts`) driving live Receiving, Putaway, StockOnHand, OutboundOrders, PickWaves, Picking, Packing, ShipmentConsolidation, and Dispatch across both facilities and responsive viewports (`docs/audits/mdm27/`).
7. **Hot-Path Performance & Migration Safety (`A09`, `A10`):** Reproducible latency/query-count measurements on hot paths and migration/rollback verification.

---

## 2. Workstream Architecture (`PG-115`–`PG-117`, `TestServer`, Live E2E)

| Workstream | Artifact / Test Target | Scope Covered |
|---|---|---|
| `MDM27-A01`, `A02`, `A03`, `A07`, `A09`, `A10` | `tests/verification/Phase73PostgresCheck/Mdm27PostgresCheck.cs` (`PG-115`) | Dual-facility (`FAC-KTM1` NP/NPR + `FAC-ORD1` US/USD) master setup, 8-policy resolution, full 9-step inbound-to-outbound lifecycle, inventory/ledger conservation reconciliation, hot-path timing |
| `MDM27-A05` | `Mdm27PostgresCheck.cs` (`PG-116`) | 2 independent `ServiceProvider` nodes sharing PG16 + Redis 7 (`ConfigurationConsistencyService`, `RedisConfigurationInvalidationTransport`, `RedisConfigurationInvalidationSubscriber`, `ConfigurationInvalidationProcessor`), epoch/outbox/L1 eviction/failure recovery |
| `MDM27-A06` | `Mdm27PostgresCheck.cs` (`PG-117`) | Deterministic `Barrier(2)` concurrency & lock-order verification across 8+ cross-module races |
| `MDM27-A04` | `tests/Warehouse3PL.UnitTests/Security/Mdm27SecurityAndIsolationMatrixTests.cs` | Real-HTTP `TestServer` 9-identity RBAC & negative side-effect matrix across MDM & operational controllers |
| `MDM27-A08` | `src/UI/Nexus3PLFrontend/e2e-live/mdm27-live-ops.spec.ts` | Live ASP.NET Core + PG16 + Redis 7 operational browser E2E across Receiving → Putaway → Stock → Orders → Waves → Picking → Packing → Shipping → Dispatch + responsive screenshots (`docs/audits/mdm27/`) |

---

## 3. Acceptance & Non-Regression Criteria

- Zero new database migrations; all existing `PG-1`–`PG-114` checks remain green.
- Backend `dotnet test Warehouse3PL.slnx` ≥ 1,539 passing (0 failed, 0 skipped).
- Vitest ≥ 122 passing; Mocked Playwright = 36 passing; Live Playwright includes both `mdm26-live-admin.spec.ts` and `mdm27-live-ops.spec.ts`.
- All 3 CI jobs (`.NET Unit & Security Regression Tests`, `rollback-retry` `PG-1`–`PG-117`, `MDM-2.6 & MDM-2.7 Live Backend Playwright E2E`) pass on the final implementation commit.
