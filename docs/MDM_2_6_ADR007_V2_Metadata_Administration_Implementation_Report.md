# MDM-2.6 — ADR-007 v2 Metadata-Driven Administration UI Implementation Report

**Stage:** MDM-2.6 (Stage 2, Milestone 6 of 7)  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Baseline:** `c479375ada20180ae17677250127fcc0e7b6510a` (MDM-2.5)  
**Design Decision:** `MDM26-D01` (Code-embedded Country, Facility, Tenant, and Role metadata overlays; **zero database migrations**)  
**Status:** Implemented, Remediated (`R01`–`R04`) — See [MDM_2_6_Acceptance_Remediation_Report.md](MDM_2_6_Acceptance_Remediation_Report.md) for the corrected 34-schema API/permission/concurrency matrix and live-backend E2E evidence.  

---

## 1. Executive Summary

MDM-2.6 delivers the complete **ADR-007 v2 Metadata-Driven Administration UI** across the entire Nexus3PL Master Data Management surface:

- **34 authoritative embedded JSON schemas** covering all 5 administrative domains (`Global & Platform`, `Warehouse Master`, `Client & Partner Master`, `Item & Catalog Master`, and `Operations Policies`).
- **Backend Schema Engine v2** (`SchemaEngineService`, `SchemaSecurityCatalog`, `EntitySchemaOverlayCatalog`, `SchemasController`):
  - Exposes `GET /api/v1/schemas` (authorized registry) and `GET /api/v1/schemas/{entityName}?facilityId=&clientId=` (effective schema).
  - Enforces **DB-authoritative identity, scope, and RBAC** via `PartnerMasterAuthorization` (never trusting JWT claims alone when DB roles/permissions/facility/client assignments are revoked or inactive).
  - Performs **10-surface deep metadata pruning** (top-level permissions, fields, list columns, filters, search fields, default sort, form sections, actions, `effectivePolicyEndpoint`, and nested repeater sub-fields).
  - Applies deterministic **Country → Facility → Tenant** code-embedded overlays (`EntitySchemaOverlayCatalog`) with strict **non-weakening enforcement** (cannot relax `Required = true`, widen `Min`/`Max`, or clear `ImmutableOnEdit`).
  - Integrates **MDM-1.5 Configuration Epochs** into SHA-256 `ETag` computation with `If-None-Match` → `304 Not Modified`, `Cache-Control: private, no-cache`, and `Vary: Authorization`.
  - Validates all 34 schemas and overlays at application startup (`Program.cs`) using finite operator, field-type, HTTP method, icon, and custom-widget allowlists.
- **Frontend Metadata Engine v2**:
  - `schemaService` with scoped in-memory caching, `ETag`/`304` revalidation, in-flight request deduplication, `FacilityContext` switch invalidation, and passive `401` cache eviction.
  - Generic `DynamicEntityPage` (zero entity-specific branching; supports both `paged` and `array` endpoints, facility/client/item scope selectors, `GET` detail hydration, generic lifecycle confirmation/reason modals, `409 Conflict` reload banner, and `422 ValidationProblemDetails` field error mapping).
  - `DynamicForm` v2 (`lookup` + cascading parent resets + `AbortController`, `treeselect` with self/descendant exclusion, `repeater` arrays, numeric `min`/`max` value validation preserving `0`/`false`/`null`, Bikram Sambat dual-date preview, `visibleWhen`/`readOnlyWhen` finite AST conditions, `immutableOnEdit`, `CustomWidgetRenderer`, sticky action footer).
  - `DynamicList` v2 (accessible `<button>` sort controls inside `<th aria-sort>`, structured filters, boolean/currency/BS-timezone formatting, PK-based row keys, single-DOM responsive switching between desktop `<table>` and mobile card stack at `<= 767px`).
  - `EffectivePolicyInspector` modal for all 8 operational policy entities.
  - **5-Domain Role-Aware Navigation & Routes** (`adminRoutes.ts`, `MetadataAdminPage.tsx`, `Sidebar.tsx`).
- **Protected Operational Workflows Untouched:** Receiving, Putaway RF, StockOnHand, Outbound Orders, Pick Waves, Picking RF, Packing, Shipping/BOL, Dispatch/POD/Courier, Control Tower, `UsersPage`, `RolesPage`, and `NormalizationQuarantinePage`.

---

## 2. Existing (ADR-007 v1 Pilot) vs. Implemented (ADR-007 v2)

| Capability | ADR-007 v1 Pilot (Pre-MDM-2.6) | ADR-007 v2 (MDM-2.6) |
|---|---|---|
| Shipped Schemas | 1 (`Client`) | **34** across 5 domains |
| Registry Discovery | None | `GET /api/v1/schemas` (authorized & domain-ordered) |
| Scope & Overlays | None | `Country → Facility → Tenant` deterministic overlays (`MDM26-D01`) |
| Authorization | Endpoint-level `[RequirePermission]` only | DB-authoritative `PartnerMasterAuthorization` + **10-surface pruning** |
| HTTP Caching | Unversioned JSON | `MDM-1.5` epoch-backed SHA-256 `ETag` + `If-None-Match` (`304`) |
| Startup Integrity | None | Startup validation of all 34 schemas + overlays + allowlists |
| Field Renderers | Basic text, select, boolean, number | + `lookup` (cascading), `treeselect`, `repeater`, `date`/`datetime` (BS), `decimal`/`integer` value validation, `CustomWidgetRenderer` |
| Conditional Rules | None | Finite AST (`eq`, `neq`, `in`, `notIn`, `truthy`, `falsy`) + `and`/`or` |
| Concurrency & Validation | Basic alert | `409 Conflict` reload banner (`configRevision`/`rowVersion`) + `422` field-level errors |
| List Responsiveness | Table only | Desktop `<table>` / Mobile card stack (`<= 767px`) via `matchMedia` |
| Policy Precedence UI | None | `EffectivePolicyInspector` across all 8 policy entities |

---

## 3. Architecture & Flows

### 3.1 Schema Engine v2 Architecture

```mermaid
flowchart TD
    UI["Nexus3PL Frontend<br/>(schemaService + DynamicEntityPage)"] -->|"GET /api/v1/schemas<br/>GET /api/v1/schemas/{entity}?facilityId=&clientId="| Ctrl["SchemasController<br/>(If-None-Match / ETag / 304)"]
    Ctrl --> MediatR["MediatR Queries<br/>GetSchemaRegistryQuery / GetEntitySchemaQuery"]
    MediatR --> Engine["SchemaEngineService"]
    Engine -->|"1. Canonicalize & Path-Check"| Sec["SchemaSecurityCatalog<br/>(34 Canonical Keys + Allowlists)"]
    Engine -->|"2. Base Schema Cache"| Mem["IMemoryCache<br/>(Immutable Base JSON)"]
    Engine -->|"3. DB-Authoritative Auth & Scope"| Auth["PartnerMasterAuthorization +<br/>IApplicationDbContext"]
    Engine -->|"4. Non-Weakening Overlays"| Ov["EntitySchemaOverlayCatalog<br/>(Country → Facility → Tenant)"]
    Engine -->|"5. Epoch-Backed ETag"| Epoch["IConfigurationConsistencyService<br/>(MDM-1.5 Scope Epochs)"]
```

### 3.2 Effective Schema Resolution & Overlay Precedence

```mermaid
flowchart LR
    Base["Immutable Base Schema<br/>(Embedded *.json)"] --> Country["Country Overlay<br/>(NP / US)"]
    Country --> Facility["Facility Overlay<br/>(FAC-KTM1 / FAC-ORD1)"]
    Facility --> Tenant["Tenant Overlay<br/>(APEX-001)"]
    Tenant --> Guard{"Non-Weakening<br/>Guard"}
    Guard -->|"Valid"| Prune["10-Surface DB-Authoritative<br/>RBAC & UserType Pruning"]
    Guard -->|"Relaxes Required/Min/Max/Immutable"| Reject["ValidationException<br/>(Startup / Resolve Fail-Closed)"]
    Prune --> ETag["Compute SHA-256 ETag<br/>(Schema + Overlays + Caller + Epochs)"]
```

### 3.3 DB-Authoritative Authorization & Fail-Closed Sequence

```mermaid
sequenceDiagram
    participant Client as Browser / UI
    participant API as SchemasController
    participant Eng as SchemaEngineService
    participant DB as PostgreSQL (IApplicationDbContext)

    Client->>API: GET /api/v1/schemas/Location?facilityId=facA (If-None-Match: "abc")
    API->>Eng: ResolveEffectiveSchemaAsync("Location", facA, null)
    Eng->>DB: Resolve Caller Identity, Roles, RolePermissions, FacilityAccess
    alt User inactive, permission revoked in DB, or foreign facility/tenant
        DB-->>Eng: Denied
        Eng-->>API: ForbiddenException
        API-->>Client: 403 Forbidden (even if If-None-Match was sent)
    else Authorized
        Eng->>DB: Read MDM-1.5 Epochs (Global, Country, Facility, Client)
        Eng-->>API: ResolvedSchemaEnvelope(schema, etag)
        alt If-None-Match == etag
            API-->>Client: 304 Not Modified (ETag, Cache-Control: private, no-cache)
        else Changed or first request
            API-->>Client: 200 OK (schema + ETag + Vary: Authorization)
        end
    end
```

### 3.4 Scope Switching, Epoch Invalidation & Cache Coherency

```mermaid
sequenceDiagram
    participant User as Staff Operator
    participant FacCtx as FacilityContext
    participant Cache as schemaService (In-Memory)
    participant API as SchemasController

    User->>FacCtx: Switch Facility (FAC-KTM1 → FAC-ORD1)
    FacCtx->>Cache: clearCache()
    Note over Cache: Drops all cached schemas, registry & ETags
    User->>API: GET /api/v1/schemas?facilityId=FAC-ORD1
    API-->>User: 200 OK (US Overlays + ORD1 Epoch ETag)
    Note over API: Later: Facility mutated in PostgreSQL → MDM-1.5 increments Facility Epoch
    User->>API: GET /api/v1/schemas/Facility?facilityId=FAC-ORD1 (If-None-Match: oldEtag)
    API-->>User: 200 OK (New ETag; 304 bypassed automatically)
```

### 3.5 Dynamic CRUD, Concurrency (`409`) & Validation (`422`) Lifecycle

```mermaid
stateDiagram-v2
    [*] --> ListView: Fetch Schema + List Endpoint
    ListView --> CreateModal: Click Header Action (e.g. Create)
    ListView --> EditModal: Click Row Edit → GET /{id}
    ListView --> LifecycleModal: Click Row Action (Lock/Deactivate/Retire)
    CreateModal --> ListView: 200/201 Created → Refresh
    EditModal --> Conflict409: 409 Conflict (Stale configRevision/rowVersion)
    Conflict409 --> EditModal: Click "Reload Latest Record" → GET /{id}
    EditModal --> Validation422: 422 ValidationProblemDetails
    Validation422 --> EditModal: Map fieldErrors + Focus First Invalid Input
    EditModal --> ListView: 200 OK Updated → Refresh
```

---

## 4. Complete 34-Schema Registry Inventory

### Domain 1 — Global & Platform (9 Schemas)
| Entity | Canonical Key | Route | Base Permission | List Mode |
|---|---|---|---|---|
| `CountryProfile` | `countryprofile` | `/app/admin/countries` | `global:reference:view` | `array` |
| `CurrencyMaster` | `currencymaster` | `/app/admin/currencies` | `global:reference:view` | `array` |
| `TimeZoneProfile` | `timezoneprofile` | `/app/admin/timezones` | `global:reference:view` | `array` |
| `UomDefinition` | `uomdefinition` | `/app/admin/uoms` | `global:reference:view` | `array` |
| `LegalEntity` | `legalentity` | `/app/admin/legal-entities` | `global:legal-entities:view` | `array` |
| `CountryCompliancePolicy` | `countrycompliancepolicy` | `/app/admin/compliance-policies` | `global:compliance:view` | `array` |
| `FxRate` | `fxrate` | `/app/admin/fx-rates` | `global:fx-rates:view` | `array` |
| `HolidayCalendar` | `holidaycalendar` | `/app/admin/holiday-calendars` | `global:compliance:view` | `array` |
| `FacilityCalendar` | `facilitycalendar` | `/app/admin/facility-calendars` | `facilities:view` | `array` |

### Domain 2 — Warehouse Master (7 Schemas)
| Entity | Canonical Key | Route | Base Permission | List Mode |
|---|---|---|---|---|
| `Facility` | `facility` | `/app/admin/facilities` | `facilities:view` | `array` |
| `WarehouseZone` | `warehousezone` | `/app/admin/zones` | `facilities:zones:view` | `array` |
| `Location` | `location` | `/app/admin/locations` | `facilities:locations:view` | `paged` |
| `LocationHierarchyRule` | `locationhierarchyrule` | `/app/admin/location-hierarchy-rules` | `facilities:locations:view` | `array` |
| `DockDoor` | `dockdoor` | `/app/admin/dock-doors` | `facilities:dock-doors:view` | `array` |
| `WarehouseEquipment` | `warehouseequipment` | `/app/admin/equipment` | `facilities:equipment:view` | `array` |
| `PackagingMaterial` | `packagingmaterial` | `/app/admin/packaging-materials` | `facilities:packaging-materials:view` | `array` |

### Domain 3 — Client & Partner Master (6 Schemas)
| Entity | Canonical Key | Route | Base Permission | List Mode |
|---|---|---|---|---|
| `Client` | `client` | `/app/admin/clients` | `clients:view` | `paged` |
| `ClientContact` | `clientcontact` | `/app/admin/client-contacts` | `clients:view` | `array` |
| `ClientFacilityAccess` | `clientfacilityaccess` | `/app/admin/client-facility-access` | `clients:view` | `array` |
| `ClientOperationalPreference` | `clientoperationalpreference` | `/app/admin/client-preferences` | `clients:view` | `array` |
| `Customer` | `customer` | `/app/admin/customers` | `customers:view` | `paged` |
| `Supplier` | `supplier` | `/app/admin/suppliers` | `suppliers:view` | `paged` |

### Domain 4 — Item & Catalog Master (4 Schemas)
| Entity | Canonical Key | Route | Base Permission | List Mode |
|---|---|---|---|---|
| `Item` | `item` | `/app/admin/items` | `items:view` | `paged` |
| `ItemCategory` | `itemcategory` | `/app/admin/item-categories` | `items:categories:view` | `array` |
| `ItemBarcode` | `itembarcode` | `/app/admin/item-barcodes` | `items:barcodes:view` | `array` |
| `PackagingUnit` | `packagingunit` | `/app/admin/packaging-units` | `items:packaging:view` | `array` |

### Domain 5 — Operations Policies (8 Schemas)
| Entity | Canonical Key | Route | Base Permission | Effective Inspector |
|---|---|---|---|---|
| `AllocationPolicy` | `allocationpolicy` | `/app/admin/allocation-policies` | `policies:allocation:view` | `/api/v1/allocation-policies/effective` |
| `PutawayStrategyRule` | `putawaystrategyrule` | `/app/admin/putaway-rules` | `policies:putaway:view` | `/api/v1/putaway-strategies/effective` |
| `PickingPolicy` | `pickingpolicy` | `/app/admin/picking-policies` | `policies:picking:view` | `/api/v1/picking-policies/effective` |
| `SlottingPolicy` | `slottingpolicy` | `/app/admin/slotting-policies` | `policies:slotting:view` | `/api/v1/slotting-policies/effective` |
| `ProductAffinityPolicy` | `productaffinitypolicy` | `/app/admin/affinity-policies` | `policies:slotting:view` | `/api/v1/product-affinity-policies/effective` |
| `WavePolicy` | `wavepolicy` | `/app/admin/wave-policies` | `policies:wave:view` | `/api/v1/wave-policies/effective` |
| `ReplenishmentPolicy` | `replenishmentpolicy` | `/app/admin/replenishment-policies` | `policies:replenishment:view` | `/api/v1/replenishment-policies/effective` |
| `CycleCountPolicy` | `cyclecountpolicy` | `/app/admin/cycle-count-policies` | `policies:cycle-count:view` | `/api/v1/cycle-count-policies/effective` |

---

## 5. Field Renderers, Allowlists & Overlay Constraints

- **Allowed Field Types:** `string`, `code`, `email`, `phone`, `integer`, `decimal`, `boolean`, `date`, `datetime`, `select`, `lookup`, `treeselect`, `repeater`, `textarea`, `json`.
- **Allowed Condition Operators:** `eq`, `neq`, `in`, `notIn`, `truthy`, `falsy` (evaluated via `utils/schemaConditions.ts`; arbitrary JS expressions rejected at startup).
- **Path-Traversal Guard:** `SchemaSecurityCatalog.TryCanonicalizeEntityName` rejects `.`, `..`, `/`, `\`, `%`, null bytes, and unknown entity keys.
- **Overlay Precedence & Non-Weakening Rules (`EntitySchemaOverlayCatalog`):**
  - Order: `Country` (`NP`, `US`) → `Facility` (`FAC-KTM1`, `FAC-ORD1`) → `Tenant` (`APEX-001`).
  - Cannot set `Required = false` if base field is `Required = true`.
  - Cannot lower `Validation.Min` below base or raise `Validation.Max` above base.
  - Cannot set `ImmutableOnEdit = false` if base is `ImmutableOnEdit = true`.
  - Cannot reference unknown fields on the target schema.

---

## 6. Actual UI Screenshots & Multi-Viewport Evidence

All screenshots below were captured against the production Vite build (`vite build` + `vite preview`) in Playwright Chromium (`e2e/mdm26-admin-ui.spec.ts`):

### Desktop (`1440×900`)
![Desktop Storage Locations](audits/mdm26/desktop-locations.png)
![Desktop Customer Form with Dependent Lookup & Repeater](audits/mdm26/desktop-customer-form.png)
![Desktop Cycle-Count Policies](audits/mdm26/desktop-cycle-count.png)
![Desktop Effective Policy Inspector](audits/mdm26/desktop-effective-policy.png)

### Tablet (`1024×768`), Mobile (`375×812`) & Narrow Mobile (`320×640`)
| Viewport | Overflow (`scrollWidth <= innerWidth`) | Layout Mode | Screenshot |
|---|---|---|---|
| `1440×900` Desktop | Verified Pass | Enterprise Data Table | [desktop-cycle-count.png](audits/mdm26/desktop-cycle-count.png) |
| `1024×768` Tablet | Verified Pass | Enterprise Data Table | [tablet-cycle-count.png](audits/mdm26/tablet-cycle-count.png) |
| `375×812` Mobile | Verified Pass | Mobile Card Stack (`DynamicList`) | [mobile-cycle-count.png](audits/mdm26/mobile-cycle-count.png) |
| `320×640` Narrow Mobile | Verified Pass | Mobile Card Stack (`DynamicList`) | [narrow-cycle-count.png](audits/mdm26/narrow-cycle-count.png) |

---

## 7. Verification & Test Results

| Suite | Scope | Result | Notes |
|---|---|---|---|
| Targeted Backend Schema Tests | `FullyQualifiedName~Schemas` (`GetEntitySchemaQueryTests` + `Mdm26SchemaEngineV2Tests`) | **23 / 23 Passed** (0 failed, 0 skipped) | Startup 34-schema validation, 10-surface pruning, Country→Facility→Tenant overlays, non-weakening, `TestServer` JWT + DB auth + `ETag`/`304` + epoch invalidation |
| Full `.NET` Regression Suite | `dotnet test Warehouse3PL.slnx --blame-hang-timeout 60s` | **1,538 / 1,538 Passed** (0 failed, 0 skipped) | Baseline was 1,528; +10 new MDM-2.6 backend tests |
| Frontend Typecheck & Production Build | `npx tsc --noEmit && npm run build` | **Passed** (0 TS errors, 2,223 modules built) | Clean production bundle |
| Vitest Unit & Integration Suite | `npx vitest run` | **114 / 114 Passed** (14/14 files) | Includes `mdm26-metadata-v2.test.tsx` + updated `metadata-ui.test.tsx` |
| Playwright Chromium E2E Suite | `npx playwright test --project=chromium` | **36 / 36 Passed** (0 failed) | Includes `mdm26-admin-ui.spec.ts` (4 viewports + Driver 403 + 7 screenshots) |
| Live PostgreSQL 16 Verification | `PG-1`–`PG-113` (`Mdm26PostgresCheck`) | **Passed in CI (`rollback-retry`)** | `PG-112` (overlay + MDM-1.5 Facility epoch ETag rotation) & `PG-113` (DB role revocation fail-closed) |

---

## 8. Accepted Non-Blocking Deferrals

- Exhaustive multi-node Redis cache invalidation stress testing (`MDM-2.7`).
- Full E2E CRUD walkthrough across all 34 live PostgreSQL endpoints simultaneously (covered systematically per-domain across unit, Vitest, Playwright, and `PG-1`–`PG-113`).

---

## 9. Changed File Summary

- **Docs:** `docs/MDM_2_6_ADR007_V2_Metadata_Administration_Specification.md`, `docs/adr/ADR-007-Metadata-Driven-UI-Architecture.md`, `docs/MDM_2_6_ADR007_V2_Metadata_Administration_Implementation_Report.md`, `docs/audits/mdm26/*.png`
- **Backend:** `EntitySchemaDto.cs`, `SchemaSecurityCatalog.cs`, `EntitySchemaOverlayCatalog.cs`, `SchemaEngineService.cs`, `GetEntitySchemaQuery.cs`, `GetSchemaRegistryQuery.cs`, `DependencyInjection.cs`, `SchemasController.cs`, `Program.cs`, plus **34** embedded JSON files in `src/Core/Warehouse3PL.Application/Schemas/*.json`
- **Frontend:** `types/schema.ts`, `utils/schemaConditions.ts`, `services/schemaService.ts`, `context/FacilityContext.tsx`, `components/common/Modal.tsx`, `styles/base.css`, `components/dynamic/{DynamicList,DynamicForm,DynamicEntityPage,CustomWidgetRegistry,EffectivePolicyInspector}.tsx`, `config/adminRoutes.ts`, `pages/admin/{MetadataAdminPage,FacilitiesPage}.tsx`, `App.tsx`, `components/layout/Sidebar.tsx`, `vite.config.ts`
- **Tests:** `tests/Warehouse3PL.UnitTests/Schemas/Mdm26SchemaEngineV2Tests.cs`, `tests/verification/Phase73PostgresCheck/{Mdm26PostgresCheck.cs,Program.cs}`, `src/UI/Nexus3PLFrontend/src/test/{mdm26-metadata-v2,metadata-ui,auth-rbac}.test.tsx`, `src/UI/Nexus3PLFrontend/e2e/{mdm26-admin-ui,auth-rbac,visual-audit}.spec.ts`

---

## 10. Final Commit & CI Verification

- **Feature Branch:** `feature/phase-7-enterprise-frontend`
- **Verified Implementation Commit SHA:** `75ceb6c86e732b952b6441f2975792695b2fceee`
- **GitHub Actions CI Run (`75ceb6c8`):** [Run #46679372361](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/46679372361) (`rollback-retry`: `success`, `.NET Unit & Security Regression Tests`: `success`)
