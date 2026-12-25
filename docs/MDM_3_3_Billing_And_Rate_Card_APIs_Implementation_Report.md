# MDM-3.3 — Billing & Rate Card APIs Implementation Report

**Date:** December 4, 2026  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Baseline:** `cada99ff5ac2dbb6d4f18abca3004f0101f56529`  
**Implementation Commit SHA:** `05257f80b804a2ee068c5574e110bfea155b1aa8` (core implementation `dc729ec12707b2549e3bf19266266d51dacc47a3` + `PG-120` test alignment `05257f80b804a2ee068c5574e110bfea155b1aa8`)  
**Verified CI Run:** [GitHub Actions Run #47273509444](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47273509444) — `completed / success` (`3/3` jobs passed)  
**Status:** Submitted for MDM-3.3 Independent Acceptance Gate

---

## 1. Implemented Endpoint & Permission Matrix

### 1.1 `RateCardsController` (`/api/v1/rate-cards`)
| Method & Route | Permission | Purpose & Key Guarantees |
| :--- | :--- | :--- |
| `GET /api/v1/rate-cards` | `billing:view` | Lists `RateCardDto`s with schedules/lines/tiers; Staff scoped to `ClientFacilityAccess` facility clients, Client users self-scoped. |
| `GET /api/v1/rate-cards/{id}` | `billing:view` | Returns `RateCardDto` details (`404` if missing, `403` on unauthorized client/facility). |
| `POST /api/v1/rate-cards` | `billing:manage-rates` | Creates draft `RateCard`, validating active `Client` and optional `DefaultFacilityId`. |
| `POST /api/v1/rate-cards/{id}/activate` | `billing:manage-rates` | Activates `RateCard` (rejects archived). |
| `POST /api/v1/rate-cards/{id}/supercede` | `billing:manage-rates` | Marks `RateCard` as `Superceded`. |
| `POST /api/v1/rate-cards/{id}/archive` | `billing:manage-rates` | Archives `RateCard` for historical retention. |
| `POST /api/v1/rate-cards/{id}/schedules` | `billing:manage-rates` | Adds effective-dated `RateCardScheduleDto` under PostgreSQL advisory lock (`RATE_CARD_SCHEDULE`), rejecting overlaps and `DefaultFacilityId` conflicts. |
| `POST /api/v1/rate-cards/{id}/schedules/{scheduleId}/lines` | `billing:manage-rates` | Adds `RateCardLineDto` + optional volume tiers; validates `schedule.RateCardId == id` and blocks line mutation on active schedules already referenced by `BillableActivities`. |
| `POST /api/v1/rate-cards/{id}/schedules/{scheduleId}/activate` | `billing:manage-rates` | Activates schedule under PostgreSQL advisory lock, preventing concurrent overlapping activations. |
| `POST /api/v1/rate-cards/{id}/schedules/{scheduleId}/expire` | `billing:manage-rates` | Sets schedule `EffectiveToUtc`. |
| `POST /api/v1/rate-cards/{id}/schedules/{scheduleId}/supercede` | `billing:manage-rates` | Supersedes schedule with optional `SupercededAtUtc`. |
| `POST /api/v1/rate-cards/{id}/schedules/{scheduleId}/archive` | `billing:manage-rates` | Archives schedule. |
| `GET /api/v1/rate-cards/effective-schedule` | `billing:view` | Resolves active schedule by client/facility/timestamp/currency; `requireFacilitySpecific=true` rejects missing facility schedules instead of falling back to default. |
| `GET /api/v1/rate-cards/effective-rate` | `billing:view` | Resolves active `(Schedule, Line)` DTO; `requireFacilitySpecific=true` rejects missing facility rates instead of silently using a default rate. |

### 1.2 `BillingController` (`/api/v1/billing`)
| Method & Route | Permission | Purpose & Key Guarantees |
| :--- | :--- | :--- |
| `GET /api/v1/billing/periods` | `billing:view` | Lists `BillingPeriodDto`s with client self-scoping and Staff facility-client scoping. |
| `GET /api/v1/billing/periods/{periodId}` | `billing:view` | Retrieves `BillingPeriodDto` (`404` if missing). |
| `POST /api/v1/billing/periods` | `billing:generate-invoices` | Creates an `Open` billing period. |
| `POST /api/v1/billing/periods/{periodId}/lock` | `billing:generate-invoices` | Locks a billing period. |
| `POST /api/v1/billing/periods/{periodId}/reopen` | `billing:generate-invoices` | Reopens a locked billing period. |
| `POST /api/v1/billing/periods/{periodId}/close` | `billing:generate-invoices` | Closes a billing period. |
| `GET /api/v1/billing/activities/{activityId}` | `billing:view` | Retrieves `BillableActivityDto` (`404` if missing). |
| `GET /api/v1/billing/activities` | `billing:view` | Queries activities by client, period, facility, status, or `(sourceType, sourceId)`. |
| `GET /api/v1/billing/activities/unrated` | `billing:view` | Lists `PendingRating` activities for a client/optional period. |
| `POST /api/v1/billing/activities` | `billing:generate-invoices` | Records a billable activity with `(ClientId, IdempotencyKey)` deduplication. |
| `POST /api/v1/billing/activities/batch` | `billing:generate-invoices` | Atomically records a batch of billable activities (every item authorized). |
| `POST /api/v1/billing/activities/{activityId}/rate` | `billing:generate-invoices` | Rates a single activity using server-derived `UserId` (`BillableActivityDto`). |
| `POST /api/v1/billing/activities/rate-batch` | `billing:generate-invoices` | Batch-rates pending activities for a client/facility/period using server-derived `UserId`. |
| `POST /api/v1/billing/storage/snapshots/{snapshotId}/rate` | `billing:generate-invoices` | Rates a finalized `DailyInventorySnapshot` using server-derived `UserId`. |
| `POST /api/v1/billing/periods/{periodId}/reconcile-spend` | `billing:generate-invoices` | Reconciles `MinimumMonthlySpend` commitment with idempotent shortfall adjustment. |
| `POST /api/v1/billing/runs/preview` | `billing:generate-invoices` | Executes `BillingRunService` with forced `DryRun: true` and server-derived `InitiatedByUserId`; persists no invoices or sequence numbers. |
| `POST /api/v1/billing/runs` | `billing:generate-invoices` | Executes billing run with server-derived `InitiatedByUserId`, preserving MDM-3.2 mandatory financial resolution, legal entity validation, snapshots, and `InvoiceSequence` locking. |

---

## 2. Existing Services Reused
- `IRateCardService` / [`RateCardService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RateCardService.cs) (hardened with PostgreSQL `RATE_CARD_SCHEDULE` advisory locks, `RateCard.Status == Active` + `DefaultFacilityId` enforcement, `requireFacilitySpecific` support, historical schedule line mutation protection, and lifecycle helpers).
- `IBillableActivityService` / [`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs).
- `IRatingEngineService` / [`RatingEngineService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RatingEngineService.cs).
- `IStorageBillingService` / [`StorageBillingService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/StorageBillingService.cs).
- `IBillingRunService` / [`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs) (fixed unlinked activity period assignment order before `MarkInvoiced` so storage/unlinked activities invoice cleanly).
- `IFinancialConfigurationResolver` / [`FinancialConfigurationResolver.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/FinancialConfigurationResolver.cs).
- Internal ingestion/infrastructure services (`IHandlingActivityIngestionService`, `IInventorySnapshotService`) remain internal and were not exposed publicly.

---

## 3. Authorization & Scope Protections
Implemented [`BillingAuthorization.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Security/BillingAuthorization.cs) and registered it in [`DependencyInjection.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/DependencyInjection.cs):
- DB-authoritative identity, active status, `UserType`, `Role`, and `RolePermission` verification (rejects unauthenticated `401`, inactive/deleted/Driver `403`, and forged `SuperAdmin` claims `403`).
- Strict separation of `billing:view`, `billing:manage-rates`, and `billing:generate-invoices`.
- Client self-scoping for authorized financial reads; all mutations strictly Staff-only (`403` for Client accounts).
- Scoped Staff mutations require active `ClientFacilityAccess` (`FacilityAccessStatus.Active`) and matching `AssignedFacilityId`; `SuperAdmin` retains platform-wide financial administration.
- Conflicting `X-Tenant-Id` and `X-Facility-Id` headers rejected (`400`); nested `schedule.RateCardId == id` and `period.ClientId == clientId` validated; acting `UserId` always derived from the verified caller.

---

## 4. Database Changes
- **New Migrations Added:** `0` (all accepted migrations preserved unchanged).

---

## 5. Verification & Consolidated CI Evidence
- **Local Targeted `.NET` Billing Tests (`FullyQualifiedName~Billing`):** `127/127` passed (`Failed: 0, Passed: 127, Skipped: 0, Total: 127, Duration: 26 s`), including [`Mdm33BillingAndRateCardApisTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm33BillingAndRateCardApisTests.cs).
- **Local `Phase73PostgresCheck` Build:** `0 Warning(s), 0 Error(s)`.
- **GitHub Actions CI ([Run #47273509444](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47273509444)) on `05257f80b804a2ee068c5574e110bfea155b1aa8` (`3/3` jobs passed):**
  - **`.NET Unit & Security Regression Tests` (`144841588361`):** `completed / success` — `Passed! - Failed: 0, Passed: 1551, Skipped: 0, Total: 1551, Duration: 1 m 40 s`.
  - **`MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`144841588478`):** `completed / success` — `2 passed (29.3s)`.
  - **`rollback-retry` (`144841588049`):** `completed / success` — `PG-1` through `PG-120` passed, including `[PASS] PG-120: MDM-3.3 RateCardsController & BillingController HTTP authorization, concurrent schedule overlap lock, dry-run isolation, and concurrent billing run idempotency passed.` ([`Mdm33PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm33PostgresCheck.cs)).

---

## 6. Explicitly Deferred Dependencies
- **MDM-3.4:** `InvoicesController`, `PaymentsController`, AR ledger & credit-note workflow expansion.
- **MDM-3.5:** CBMS readiness & statutory queue tracking.
- **MDM-3.6:** Billing & tax frontend (`/app/billing`).
- **MDM-5.2 / TD-01:** External statutory/carrier connectors and `StockOnHand` handling-unit uniqueness migration.
