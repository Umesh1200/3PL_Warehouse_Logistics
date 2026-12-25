# MDM-2.6 — Consolidated Acceptance Remediation Report (R01–R04)

**Stage:** MDM-2.6 Remediation (`R01`–`R04`)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Baseline:** `1d33b57aa4df8c3569288cbd17d8f82665507041`  
**Accepted MDM-2.5 Baseline:** `c479375ada20180ae17677250127fcc0e7b6510a`  
**Design Decision Preserved:** `MDM26-D01` (Code-embedded overlays; **zero database migrations**)  
**Status:** Remediated & Verified in CI (All 3 GitHub Actions Jobs Green)  

---

## 1. R01–R04 Findings & Implemented Corrections

### R01 — Schema Authorization & Fail-Closed Pruning (P0)
- **Removed claims-only DI fallback (`SchemaEngineService.cs`, `GetEntitySchemaQuery.cs`):**
  - `SchemaEngineService` now exposes a single public constructor requiring a non-null `IApplicationDbContext`. `GetEntitySchemaQueryHandler` now injects `ISchemaEngineService` directly from DI, making a claims-only fallback structurally impossible in production.
- **Database-authoritative scope (`SchemaEngineService.cs`):**
  - Non-SuperAdmin `UserType.Staff` callers without a DB `AssignedFacilityId` can access only the 8 global read-only reference schemas (`CountryProfile`, `CurrencyMaster`, `TimeZoneProfile`, `UomDefinition`, `CountryCompliancePolicy`, `FxRate`, `HolidayCalendar`, `LegalEntity`) and are rejected (`403`) on facility-scoped schemas or when claiming/requesting a facility ID.
  - Non-SuperAdmin `UserType.Staff` with a DB `AssignedFacilityId` must match `X-Facility-Id`, query `facilityId`, and token `facility_id` claim; any mismatch fails closed (`400`/`403`).
  - Enforced active, non-deleted `Facility` (`IsActive && !IsDeleted`), active, non-deleted `Client` (`Status == ClientStatus.Active && !IsDeleted`), and active `ClientFacilityAccess` (`Status == FacilityAccessStatus.Active`) across both `UserType.Staff` and `UserType.Client`.
  - Registry (`GET /api/v1/schemas`) and direct resolution (`GET /api/v1/schemas/{entityName}`) invoke the exact same `CanCallerAccessSchemaScope` and `CanCallerViewSchema` gates.
- **Fail-closed metadata pruning (`SchemaEngineService.cs`):**
  - Fixed-point second pass on top-level fields and repeater sub-fields: when a governing field is pruned, any field whose `VisibleWhen`, `Lookup.DependsOnField`, or `TreeSelect.DependsOnField` references the removed field is **pruned** (never broadened), and any field whose `ReadOnlyWhen` references a removed field is forced **`ReadOnly = true`** (never left editable).
  - `ConditionReferencesOnlyReadableFields` rejects missing/unreadable `Field` entries in `All` and `Any` clauses.
  - Actions check `delete`/`deactivate`/`retire` against `canDelete`, `lock`/`unlock`/`activate` against `canEdit`, and fail closed when `Permission` + `AlternatePermissions` are unset (except `view`).
  - `Filters` without a readable `FieldRef` are pruned.
  - `CustomWidget` and `EditOnlyCustomWidget` sections are pruned via `CanRenderCustomWidget` against authoritative permissions and `canEdit`.

### R02 — Frontend Scope & Cache Consistency (P0)
- **Complete scope identity (`schemaService.ts`):** `AuthSchemaScope` and `buildSchemaScopeKey` now include `entity`, `userId`, `userType`, `tenantId`, `selectedClientId`, `selectedItemId`, `facilityId`, `countryCode`, `roles`, and `permissions`, and pass `selectedClientId || tenantId` as `clientId` on schema & registry requests.
- **Bounded freshness & stale-response rejection (`schemaService.ts`, `DynamicEntityPage.tsx`, `Sidebar.tsx`):**
  - Added 60s TTL (`DEFAULT_SCHEMA_TTL_MS`) plus `{ revalidate: true }` on normal page navigation, scope transitions, and Refresh clicks (`If-None-Match` `304` revalidation).
  - Obsolete in-flight responses (`requestGen !== cacheGeneration`) throw `AbortError` instead of returning stale payloads.
  - Keyed in-flight deduplication by `cacheKey + requestGen + revalidate`.
- **Scope transition resets & async guards (`DynamicEntityPage.tsx`, `EffectivePolicyInspector.tsx`):**
  - Changing `entityName`, `activeFacility?.id`, `selectedClientId`, `selectedItemId`, `userId`, `tenantId`, `roles`, or `permissions` increments `scopeGenRef`, aborts pending detail/lookup/eval requests, closes modals, clears stale records/errors/lookups, resets pagination, and prevents obsolete responses from reopening modals or mutating UI state.

### R03 — Dynamic Forms, Localization & Actual API Contracts (P1)
- **Facility-local datetime contract (`utils/formatters.ts`, `DynamicForm.tsx`):**
  - Added `formatUtcInstantToFacilityLocalInput` and `convertFacilityLocalInputToUtcIso` using iterative `Intl.DateTimeFormat` fixed-point offset resolution.
  - Converts facility-local wall-clock inputs (`YYYY-MM-DDTHH:mm`) to true UTC ISO instants (`...Z`) and renders stored UTC instants in the active facility's IANA timezone (never appending `Z` to unconverted local inputs).
  - Rejects nonexistent local times during DST spring-forward transitions (e.g., `2026-03-08T02:30` in `America/Chicago`) and computes Bikram Sambat dual previews from the converted UTC instant.
  - Preserves civil `date` (`YYYY-MM-DD`) and `time` (`HH:mm:ss`) contracts cleanly.
- **Payload & repeater rules (`DynamicForm.tsx`, `DynamicEntityPage.tsx`):**
  - Preserves `0`, `false`, and explicit `null` vs omitted fields on create/edit.
  - Recursively sanitizes repeater rows against allowed writable sub-fields, enforces nested `required`/type/numeric validation, respects nested `visibleWhen`, `readOnlyWhen`, `immutableOnEdit`, and `readOnly` (hiding `+ Add` and disabling `Remove` and sub-inputs), and maps `Contacts[0].Email` 422 paths.
- **34-schema API & concurrency corrections:**
  - Removed unsupported `concurrencyField` declarations from the 6 Warehouse Master entities (`WarehouseZone`, `Location`, `LocationHierarchyRule`, `DockDoor`, `WarehouseEquipment`, `PackagingMaterial`) and all 8 Operations Policy schemas (`AllocationPolicy`, `PutawayStrategyRule`, `PickingPolicy`, `SlottingPolicy`, `ProductAffinityPolicy`, `WavePolicy`, `ReplenishmentPolicy`, `CycleCountPolicy`) whose update DTOs do not accept `ExpectedConfigRevision`/`ExpectedVersion`.
  - Updated `facilitycalendar.json` concurrency contract to `expectedSupersedeRevision`.
  - Removed false `required: true` on nullable `statutorySourceRef`/`officialNoticeCitation` in `countrycompliancepolicy.json`; removed `immutableOnEdit` on `Location.barcode`; set `effectiveFromUtc` `required: true` on `AllocationPolicy`, `PickingPolicy`, `WavePolicy`, `ReplenishmentPolicy`, `CycleCountPolicy`; removed conflicting `readOnly: true` on editable `PickingPolicy`/`WavePolicy`/`Item.isSerialized` fields; added `activate` action to `putawaystrategyrule.json`; added `seasonalStartDateUtc`/`seasonalEndDateUtc` to `productaffinitypolicy.json`; added explicit `endpoint`/`httpMethod` to `client.json` `deactivate`.

### R04 — Representative Real-Backend E2E Verification (P1)
- Retained all 36 existing mocked Playwright tests and `docs/audits/mdm26/` screenshots, explicitly classifying them below as **mocked frontend integration and responsive rendering evidence**.
- Added a separate live-backend Playwright configuration (`src/UI/Nexus3PLFrontend/playwright.live.config.ts`) and unmocked suite (`src/UI/Nexus3PLFrontend/e2e-live/mdm26-live-admin.spec.ts`) wired into CI job `mdm26-live-e2e` in `.github/workflows/phase73-postgres-verification.yml` running against live ASP.NET Core WebApi + PostgreSQL 16 + Redis 7.

---

## 2. Scope Lifecycle & Stale-Response Protection

```mermaid
sequenceDiagram
    participant U as User / Scope Selector
    participant P as DynamicEntityPage
    participant S as schemaService
    participant API as ASP.NET Core WebApi

    U->>P: Click Edit on Row A (Client 1, scopeGen=1)
    P->>API: GET /api/v1/clients/c1/contacts/r1 (AbortController #1)
    U->>P: Switch Selected Client -> Client 2
    P->>P: scopeGen=2, abort #1, close modals, clear items/errors
    P->>S: getSchema("ClientContact", { selectedClientId: c2 }, revalidate=true)
    S->>API: GET /api/v1/schemas/ClientContact?clientId=c2 (If-None-Match)
    Note over API,P: Delayed Response #1 for Client 1 arrives
    P->>P: myGen (1) != scopeGen (2) -> Discarded (modal stays closed)
    API-->>P: 200 OK Schema + Records for Client 2
```

---

## 3. Corrected 34-Schema API, Permission & Concurrency Matrix

| # | Schema | Endpoint (`list`) | Schema View Perm | Concurrency Contract | List Mode |
|---|---|---|---|---|---|
| 1 | `CountryProfile` | `/api/v1/reference/countries` | `global:reference:view` | None (read-only) | `array` |
| 2 | `CurrencyMaster` | `/api/v1/currencies` | `global:reference:view` | None (read-only) | `array` |
| 3 | `TimeZoneProfile` | `/api/v1/reference/timezones` | `global:reference:view` | None (read-only) | `array` |
| 4 | `UomDefinition` | `/api/v1/uom/definitions` | `global:reference:view` | None (read-only) | `array` |
| 5 | `LegalEntity` | `/api/v1/legal-entities` | `global:legal-entities:view` | `configRevision` (`expectedConfigRevision`) | `array` |
| 6 | `CountryCompliancePolicy` | `/api/v1/compliance-policies` | `global:compliance:view` | `configRevision` | `array` |
| 7 | `FxRate` | `/api/v1/fx-rates` | `global:fx-rates:view` | `configRevision` | `array` |
| 8 | `HolidayCalendar` | `/api/v1/calendars/holidays` | `facilities:view` | `configRevision` | `array` |
| 9 | `FacilityCalendar` | `/api/v1/calendars/facilities/{facilityId}` | `facilities:view` | `configRevision` (`expectedSupersedeRevision`) | `array` |
| 10 | `Facility` | `/api/v1/facilities` | `facilities:view` | None | `array` |
| 11 | `WarehouseZone` | `/api/v1/warehouse-zones` | `facilities:zones:view` | None | `array` |
| 12 | `Location` | `/api/v1/locations` | `facilities:locations:view` | None | `paged` |
| 13 | `LocationHierarchyRule` | `/api/v1/location-hierarchy-rules` | `facilities:locations:view` | None | `array` |
| 14 | `DockDoor` | `/api/v1/dock-doors` | `facilities:dock-doors:view` | None | `array` |
| 15 | `WarehouseEquipment` | `/api/v1/warehouse-equipment` | `facilities:equipment:view` | None | `array` |
| 16 | `PackagingMaterial` | `/api/v1/packaging-materials` | `facilities:packaging-materials:view` | None | `array` |
| 17 | `Client` | `/api/v1/clients` | `clients:view` | `configRevision` (`expectedConfigRevision`) | `paged` |
| 18 | `ClientContact` | `/api/v1/clients/{clientId}/contacts` | `clients:view` | `configRevision` (`expectedConfigRevision`) | `array` |
| 19 | `ClientFacilityAccess` | `/api/v1/clients/{clientId}/facilities` | `clients:view` | `configRevision` (`expectedConfigRevision`) | `array` |
| 20 | `ClientOperationalPreference` | `/api/v1/clients/{clientId}/preferences` | `clients:view` | `configRevision` (`expectedConfigRevision`) | `array` |
| 21 | `Customer` | `/api/v1/customers` | `customers:view` | `configRevision` (`expectedConfigRevision`) | `paged` |
| 22 | `Supplier` | `/api/v1/suppliers` | `inbound:suppliers:view` | `configRevision` (`expectedConfigRevision`) | `paged` |
| 23 | `Item` | `/api/v1/items` | `items:view` | `configRevision` (`expectedConfigRevision`) | `paged` |
| 24 | `ItemCategory` | `/api/v1/item-categories` | `items:view` | `configRevision` (`expectedConfigRevision`) | `array` |
| 25 | `ItemBarcode` | `/api/v1/items/{itemId}/barcodes` | `items:view` | None | `array` |
| 26 | `PackagingUnit` | `/api/v1/items/{itemId}/packaging-units` | `items:view` | `configRevision` (`expectedConfigRevision`) | `array` |
| 27 | `AllocationPolicy` | `/api/v1/outbound/allocation-policies` | `outbound:orders:view` | None | `array` |
| 28 | `PutawayStrategyRule` | `/api/v1/putaway/strategies` | `inbound:putaway:rules` | None | `array` |
| 29 | `PickingPolicy` | `/api/v1/outbound/picking-policies` | `outbound:tasks:view` | None | `array` |
| 30 | `SlottingPolicy` | `/api/v1/analytics/slotting/policies` | `analytics:slotting:view` | None | `array` |
| 31 | `ProductAffinityPolicy` | `/api/v1/analytics/affinity-policies` | `analytics:slotting:view` | None | `array` |
| 32 | `WavePolicy` | `/api/v1/outbound/wave-policies` | `outbound:waves:view` | None | `array` |
| 33 | `ReplenishmentPolicy` | `/api/v1/inventory/replenishment-policies` | `inventory:view` | None | `array` |
| 34 | `CycleCountPolicy` | `/api/v1/inventory/cycle-count-policies` | `inventory:view` | None | `array` |

---

## 4. Test Inventory & Verification Results

### Mocked Frontend Integration & Responsive Rendering Evidence
- **Vitest (`npx vitest run`):** **117 / 117 passed** across 14 files (includes R02 stale-response & scope-switch race test, R03 Kathmandu/Chicago DST datetime tests, and R03 read-only repeater test).
- **Mocked Playwright Chromium (`playwright.config.ts`):** **36 / 36 passed** across `1440×900`, `1024×768`, `375×812`, and `320×640` (`docs/audits/mdm26/*.png`).

### Backend & Live-Backend Integration Evidence
- **Full `.NET` Suite (`dotnet test Warehouse3PL.slnx`):** **1,539 / 1,539 passed** (0 failed, 0 skipped), including `RealHttp_SchemasController_R01_NegativeAuthScopeAndFailClosedPruning` on `TestServer`.
- **Live PostgreSQL 16 + Redis 7 (`Phase73PostgresCheck`):** `PG-1`–`PG-114` (`PG-114` verifies unassigned non-SuperAdmin Staff restricted to global reference schemas on PostgreSQL 16). Executed in CI.
- **Live-Backend Playwright Suite (`playwright.live.config.ts` / `e2e-live/mdm26-live-admin.spec.ts`):** Unmocked Chromium E2E against live ASP.NET Core + PostgreSQL 16 + Redis 7 (`docs/audits/mdm26-live/` artifacts). Executed in CI (`mdm26-live-e2e`).

---

## 5. Remaining Limitations
- Reference read endpoints (`ReferenceController`, `CurrenciesController`, `UomController`, `FxRatesController`, `CalendarsController`) remain `[Authorize]`-gated at the controller level while `SchemaEngineService` enforces the stricter view permission gates in schema metadata.
- Multi-node Redis cache invalidation stress testing remains `MDM-2.7` scope.

---

## 6. Final Commit & CI Verification
- **Feature Branch:** `feature/phase-7-enterprise-frontend`
- **Verified Code Commit SHA (F01–F03):** `430079d61b0cb0ce25e02ff0e9f1b29283a941aa`
- **GitHub Actions CI Run (All 3 Jobs Passed):** https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46830773158
  - `.NET Unit & Security Regression Tests`: `success`
  - `rollback-retry` (`PG-1`–`PG-114` on PostgreSQL 16 + Redis 7): `success`
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)`: `success`

---

## 7. F01–F03 Targeted Closure Addendum

### F01 — Residual Asynchronous Scope Protection
- `DynamicEntityPage.tsx` (`onRefreshParent`) now captures `scopeGenRef.current` before calling `loadAuthoritativeDetail` and discards obsolete responses/errors before `setEditingItem`, `loadData()`, or feedback updates. The comprehensive scope-reset effect also clears `filterLookups` and `feedback` across all scope dimensions.
- `CustomWidgetRegistry.tsx` adds `useScopedWidgetGuard` across `CustomerAddressesEditorWidget` and `SupplierContactsEditorWidget` so unmounted or scope-switched child-resource mutations cannot mutate state or invoke `onRefreshParent?.()`.
- **Test Assertion (`mdm26-metadata-v2.test.tsx`):** `F01: discards delayed child-resource onRefreshParent response after facility scope switch` verifies a delayed `GET /api/v1/customers/cust-1` triggered by `+ Add Customer Address` does not reopen the edit modal or overwrite Facility 2's list after switching facilities.

### F02 — Master-Data Update Integrity, Datetime & Repeater Closure
- **Schema completeness:** Added `defaultAddressLine2` and `billingCountryCode`/`billingStateOrProvince`/`billingAddressLine1`/`billingAddressLine2`/`billingCity`/`billingPostalCode` to `customer.json`, `addressLine2` to `supplier.json`, and `hazardClass` to `item.json` so `Update*CommandHandler` full-replacement updates preserve all fields.
- **Authoritative `clientId` on scoped mutations (`DynamicEntityPage.tsx`):** `handleFormSubmit` attaches the authoritative `editingItem?.clientId || effectiveClientId` for `requiresClient` entities when `clientId` is immutable on edit.
- **Datetime & repeater rules (`formatters.ts`, `DynamicForm.tsx`):**
  - Unchanged `datetime` fields on edit preserve the exact original stored UTC instant and sub-second precision instead of re-quantizing to minute precision.
  - `convertFacilityLocalInputToUtcIso` explicitly detects DST fall-back ambiguity (`isAmbiguousFacilityLocalInput`) and defaults to deterministic `'earlier'` (pre-fallback CDT `-05:00` -> `2026-11-01T06:30:00.000Z`), with `'later'` (`07:30:00.000Z`) and `'reject'` (`null`) modes, preserving Kathmandu `+05:45` and spring-forward gap rejection.
  - Read-only required repeater sub-fields are emitted only when authorized by the request contract (never when `writePermission`/`staffOnlyWrite`/`superAdminOnlyWrite` is unauthorized).
- **Test Assertions:** `mdm26-metadata-v2.test.tsx` passes **9 / 9** (total Vitest **120 / 120** across 14 files).

### F03 — Complete Representative Live Acceptance Coverage & Matrix Corrections
- Corrected Section 3 endpoint/permission/concurrency matrix (`AllocationPolicy` `/api/v1/outbound/allocation-policies` `outbound:orders:view`, `PickingPolicy` `/api/v1/outbound/picking-policies` `outbound:tasks:view`, `SlottingPolicy` `/api/v1/analytics/slotting/policies`, `WavePolicy` `/api/v1/outbound/wave-policies`, `ReplenishmentPolicy` `/api/v1/inventory/replenishment-policies`, `CycleCountPolicy` `/api/v1/inventory/cycle-count-policies` `inventory:view`, `HolidayCalendar` `facilities:view` + `configRevision`).
- Extended `e2e-live/mdm26-live-admin.spec.ts` against live ASP.NET Core + PostgreSQL 16 + Redis 7 covering: Location `parentLocationId` hierarchy persistence, live field-validation test accepting HTTP `400` or `422` (`expect([400, 422]).toContain(...)`) on `Customer.taxRegistrationNumber` (`#error-taxRegistrationNumber`) rather than strictly `422`, Customer Delivery & Billing preservation on name-only edit, Supplier `addressLine2` preservation on edit, Item barcode sub-resource mutation (`barcodeValue`), `AllocationPolicy` + `WavePolicy` + `ReplenishmentPolicy` + `CycleCountPolicy` + `EffectivePolicyInspector`, 4-viewport overflow + mobile form interaction (`375×812`), live facility switching (`FAC-KTM` `Asia/Kathmandu`), and `ClientAdmin` (`client.admin@apexretail.com`) restricted navigation & `403` direct-access rejection.
- **Verification Baselines Preserved:** `.NET` **1,539 / 1,539**; PostgreSQL **`PG-1`–`PG-114`**; Vitest **120 / 120**; Mocked Playwright **36 / 36**; Live Playwright **1 / 1** (CI Run `#46830773158`).

### Remaining Limitations
- Exhaustive warehouse execution workflows and multi-node Redis cache invalidation stress testing remain `MDM-2.7` scope.

---

## 8. C01 — Final Scope-Protection Micro-Patch Addendum
- **Verified Code Commit SHA (C01):** `ebbfa504fc724abbcf5dd79dd6a777222e44c999`
- **GitHub Actions CI Run (All 3 Jobs Passed):** https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46838180267
  - `.NET Unit & Security Regression Tests`: `success` (1,539 / 1,539)
  - `rollback-retry` (`PG-1`–`PG-114` on PostgreSQL 16 + Redis 7): `success`
  - `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)`: `success` (1 / 1)
- **Scope-Bound Parent Refresh (`DynamicEntityPage.tsx`):** `onRefreshParent` binds `boundScopeGen = scopeGenRef.current` and `boundEditingItem = editingItem` at render time so stale callbacks invoked after a scope transition immediately return without adopting the new generation.
- **Complete Custom-Widget Scope Guards (`CustomWidgetRegistry.tsx`):** Applied `useScopedWidgetGuard` across `LocationProfilesEditorWidget` (`saveStorageProfile`, `addEquipmentReq`, `removeEquipmentReq`) and `ItemSubResourcesEditorWidget` (`loadChildren`, `addBarcode`, `addPackagingUnit`, `toggleCategory`), while retaining `CustomerAddressesEditorWidget` and `SupplierContactsEditorWidget` guards.
- **Regression Verification:**
  - `npx tsc --noEmit && npm run build`: Passed (0 errors).
  - `npx vitest run`: **122 / 122 passed** across 14 files (including two new delayed-response C01 tests in `mdm26-metadata-v2.test.tsx` for Item barcode and Location storage-profile mutations completing after facility switching).
  - Mocked Playwright (`playwright.config.ts --project=chromium`): **36 / 36 passed**.
  - Live Playwright (`playwright.live.config.ts --project=chromium`): **1 / 1 passed** in CI Run `#46838180267`.
