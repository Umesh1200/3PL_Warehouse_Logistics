# MDM-3.3 — Consolidated Acceptance Remediation Report (R01–R03)

**Date:** December 4, 2026  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Prior Baseline:** `13f6ba5bb050bc60743c45e0f629f2b98a300f30`  
**Implementation Commit SHA:** `6c17ec34e989a114ed1d935c2a2b25294f621a7f`  
**Verified CI Run:** [GitHub Actions Run #47278381165](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47278381165) — `completed / success` (`3/3` jobs passed)  
**Migrations Added:** `0` (all accepted migrations preserved unchanged)  
**Status:** Submitted for MDM-3.3 Independent Acceptance Gate

---

## 1. Remediation Summary (R01–R03)

### R01 — Effective Facility Authorization
- **[`BillingAuthorization.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Security/BillingAuthorization.cs):**
  - Enforces header consistency (`X-Tenant-Id`, `X-Facility-Id`) even when request identifiers are omitted, and resolves `ScopedFacilityId` from `X-Facility-Id` for `SuperAdmin` when body/query `FacilityId` is omitted.
  - Excludes revoked `ClientFacilityAccess` records (`!a.RevokedAtUtc.HasValue`) and requires `FacilityAccessStatus.Active && !a.RevokedAtUtc.HasValue` for scoped Staff mutations.
  - Blocks facility-scoped Staff from mutating client-wide (`FacilityId == null`) rate cards, schedules, or billing periods (`403 Forbidden`), preserving explicitly authorized platform-wide administration for `SuperAdmin`.
- **[`RateCardsController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/RateCardsController.cs) & [`BillingController.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/BillingController.cs):**
  - Applied authoritative `scope.ScopedClientId` and `scope.ScopedFacilityId` throughout listing, source lookup, unrated activities, batch rating, storage reconciliation, effective schedule/rate lookup, preview, and committed billing calls.
  - Validated parent `RateCard.DefaultFacilityId` together with `Schedule.FacilityId` (`schedule.FacilityId ?? schedule.RateCard.DefaultFacilityId`) across nested schedule/line endpoints and filtered `GetById` schedules for scoped Staff.

### R02 — Billing Period and Activity Integrity
- **[`BillableActivityService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillableActivityService.cs):**
  - Explicit `BillingPeriodId` attachment now validates `ClientId`, `Status == BillingPeriodStatus.Open` (rejecting `Locked`, `Closed`, and `Invoiced`), `BillingPeriod.FacilityId`, and `OccurredAtUtc` within `[StartDateUtc, EndDateUtc]`.
  - Automatic period resolution filters `(!p.FacilityId.HasValue || p.FacilityId.Value == request.FacilityId)` and rejects ambiguous open periods at the same specificity tier.
  - Period attachment (`RecordActivityAsync`) and lifecycle mutations (`LockBillingPeriodAsync`, `ReopenBillingPeriodAsync`, `CloseBillingPeriodAsync`) serialize on `ExecuteWithInvoiceSequenceLockAsync` using `billingPeriodId`.
- **[`BillingRunService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/BillingRunService.cs), [`RatingEngineService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RatingEngineService.cs) & [`StorageBillingService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/StorageBillingService.cs):**
  - Restricted unlinked-activity period inclusion strictly to `a.BillingPeriodId == null` so activities explicitly assigned to another period are never pulled in by overlapping occurrence dates.
  - Enforced `BillingPeriod.FacilityId` in preview, billing execution, batch rating, and spend reconciliation.
  - Rejected partial facility-filtered billing runs against client-wide periods whenever uninvoiced activities exist at other facilities (`PARTIAL_FACILITY_BILLING_FOR_CLIENT_WIDE_PERIOD`).

### R03 — Rate Schedule Scope, Lifecycle & Contract Gap Note
- **[`RateCardService.cs`](file:///c:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/RateCardService.cs):**
  - Normalized effective pricing scope via `Schedule.FacilityId ?? RateCard.DefaultFacilityId` consistently across `AddScheduleAsync`, `ActivateScheduleAsync`, `GetEffectiveScheduleAsync`, `GetEffectiveRateLineAsync`, and lifecycle transitions (`SupercedeRateCardAsync`, `ArchiveRateCardAsync`, `ExpireScheduleAsync`, `SupercedeScheduleAsync`, `ArchiveScheduleAsync`), all serialized under `RATE_CARD_SCHEDULE` advisory locks with post-lock state revalidation.
  - Rejected ambiguous active effective schedules (`AMBIGUOUS_EFFECTIVE_RATE_SCHEDULE`) instead of selecting by arbitrary version ordering.
  - **Effective-Date Boundary Convention:** Preserved inclusive UTC interval matching `[EffectiveFromUtc, EffectiveToUtc]` (`EffectiveFromUtc <= occurredAtUtc && (!EffectiveToUtc.HasValue || EffectiveToUtc.Value >= occurredAtUtc)`).
  - **Contractual Facility-Specific Pricing Gap:** `RateCard.DefaultFacilityId` is enforced as the authoritative facility-binding contract field (preventing facility-bound rate cards from leaking to other facilities during rating/storage billing). However, neither `RateCard` nor `Client` currently defines a `RequiresFacilitySpecificPricing` boolean field; therefore, while `RateCardsController` exposes `requireFacilitySpecific` on lookup endpoints, automatic enforcement of facility-only pricing on client-wide (`DefaultFacilityId == null`) rate cards during background rating/storage runs remains deferred unless a dedicated contract flag is introduced in a future stage.

---

## 2. Verification & CI Evidence
- **Local Targeted `.NET` Billing Tests (`FullyQualifiedName~Billing`):** `128/128` passed (`Failed: 0, Passed: 128, Skipped: 0, Total: 128, Duration: 28 s`), including [`Mdm33BillingAndRateCardApisTests.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm33BillingAndRateCardApisTests.cs).
- **Local `Phase73PostgresCheck` Build:** `0 Warning(s), 0 Error(s)`.
- **GitHub Actions CI ([Run #47278381165](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47278381165)) on `6c17ec34e989a114ed1d935c2a2b25294f621a7f` (`3/3` jobs passed):**
  - **`.NET Unit & Security Regression Tests` (`144857627668`):** `completed / success` — `Passed! - Failed: 0, Passed: 1552, Skipped: 0, Total: 1552, Duration: 1 m 9 s`.
  - **`MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` (`144857627354`):** `completed / success` — `2 passed (32.3s)`.
  - **`rollback-retry` (`144857627667`):** `completed / success` — `PG-1` through `PG-120` passed, including `[PASS] PG-120: MDM-3.3 RateCardsController & BillingController HTTP authorization, concurrent schedule overlap lock, dry-run isolation, and concurrent billing run idempotency passed.` (covering concurrent inherited vs explicit facility schedule overlap in [`Mdm33PostgresCheck.cs`](file:///c:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm33PostgresCheck.cs)).
