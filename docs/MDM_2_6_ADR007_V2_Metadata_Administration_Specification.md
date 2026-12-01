# MDM-2.6 — ADR-007 v2 Metadata-Driven Administration UI Specification

**Workstream:** `MDM-2.6` — ADR-007 v2 Metadata-Driven Administration UI  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Accepted Baseline SHA:** `c479375ada20180ae17677250127fcc0e7b6510a`  
**Protected `main` / `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Approved Design Decision (`MDM26-D01`):** Code-embedded, version-controlled Country, Facility, Tenant, and Role metadata overlays. Zero `entity_schema_overlays` or generic key-value settings tables; **no database migration**.  
**Date:** December 1, 2026

---

## 1. Purpose & Architectural Boundaries

`MDM-2.6` evolves the `ADR-007` Client pilot into a complete, security-hardened, metadata-driven administration surface covering all accepted `MDM-1` and `MDM-2.1`–`MDM-2.5` master-data and operations-policy domains — while keeping high-velocity operational workstations strictly hand-crafted.

### 1.1 Protected Operational Workflows (Remain Hand-Crafted — Never Migrated to Generic CRUD)
- Control Tower (`/app/dashboard`)
- Inbound Receiving (`/app/inbound/receiving`)
- Directed Putaway & RF Dual-Scan (`/app/inbound/putaway`)
- Stock-On-Hand Operational Ledger (`/app/inventory/stock`)
- Outbound Orders & Allocation (`/app/outbound/orders`)
- Pick Wave Execution (`/app/outbound/waves`)
- RF Directed Picking & Short-Pick Workstation (`/app/outbound/picking`)
- Packing, 3D Cartonization & Carrier Labeling (`/app/outbound/packing`)
- Shipment Consolidation & Immutable BOL (`/app/outbound/shipping`)
- Dispatch Board, Tracking, POD & Courier Handheld (`/app/transportation/dispatch`)
- Replenishment & Cycle-Count Execution Workstations (separately deferred; `MDM-2.6` delivers **policy administration** only)

### 1.2 Preserved Specialized RBAC & Diagnostic Screens
- `UsersPage` (`/app/admin/users` — role assignment matrix)
- `RolesPage` (`/app/admin/roles` — per-permission `AccessLevel` matrix)
- `NormalizationQuarantinePage` (`/app/admin/normalization-quarantine` — `MDM-1.6` steward diagnostic)

---

## 2. Backend Schema Engine v2 (`MDM26-S01`, `MDM26-S02`, `MDM26-S03`)

### 2.1 Endpoints
1. **`GET /api/v1/schemas?facilityId={Guid?}&clientId={Guid?}`** (`GetSchemaRegistryQuery`)
   - Authenticates active DB user (`PartnerMasterAuthorization.VerifyAuthenticatedCallerAsync`), rejects `UserType.Driver` (`403`), validates conflicting `X-Facility-Id` / `X-Tenant-Id` headers (`400`), and returns **only** `SchemaRegistryEntryDto` items authorized for the caller's DB-verified `UserType`, roles, permissions, and facility/tenant scope:
     - `entityName`, `title`, `pluralTitle`, `description`, `module`, `moduleOrder`, `displayOrder`, `version`, `icon` (allowlisted), `route` (`/app/admin/...`), `readOnlyCatalog`, `capabilities` (`canView`, `canCreate`, `canEdit`, `canDelete`, `authorizedActions[]`).
2. **`GET /api/v1/schemas/{entityName}?facilityId={Guid?}&clientId={Guid?}`** (`GetEntitySchemaQuery`)
   - Validates `entityName` against an explicit **allowlisted canonical registry** (`^[a-zA-Z0-9_-]{1,64}$` + exact dictionary lookup — path separators `/`, `\`, `..`, `.` or unknown names fail closed before any resource lookup).
   - Resolves authoritative scope (`VerifiedCaller`, `effectiveFacilityId`, `facilityCountryCode`, `effectiveClientId`) and verifies entity read eligibility against live PostgreSQL user/role/permission assignments and `ClientFacilityAccess`.
   - Applies deterministic overlay and pruning pipeline:
     ```mermaid
     flowchart LR
         B["1. Immutable Base Schema (MemoryCache)"] --> C["2. Country Overlay (e.g. NP / US)"]
         C --> F["3. Facility Overlay (FacilityCode / FacilityId)"]
         F --> T["4. Tenant Overlay (ClientId / AccountCode)"]
         T --> P["5. DB-Authoritative Role & UserType Pruning"]
         P --> E["6. SHA-256 Scoped ETag + MDM-1.5 Epochs"]
     ```
   - Sets `ETag: "<sha256>"`, `Cache-Control: private, no-cache`, and `Vary: Authorization, X-Facility-Id, X-Tenant-Id`.
   - Evaluates `If-None-Match` **only after** full authentication, header consistency, scope isolation, and DB permission verification succeed — returning `304 Not Modified` only when the current authorized ETag matches.

### 2.2 Overlay Safety Invariants (`MDM26-D01`)
Overlays (`Schemas/overlays/*.json` or code-registered typed `EntitySchemaOverlay` definitions validated at startup/load) **may** customize:
- Field `label`, `placeholder`, `helperText`, `defaultValue`, `unitSuffix`, `span`, `options` (subset of valid domain values only)
- Form section titles/descriptions/field ordering and list column widths/labels/default page size

Overlays **must never**:
- Weaken `required: true` to `false` or widen numeric `min`/`max` bounds
- Remove or weaken `permissions`, `readPermission`, `writePermission`, or `allowedUserTypes`
- Re-expose any field, column, repeater field, filter, lookup, or action pruned by authorization
- Inject unverified endpoints, external URLs, HTML, or non-allowlisted icons/widgets

### 2.3 Finite Declarative Condition & Operator Registry (Zero `eval`)
`VisibleWhen`, `ReadOnlyWhen`, and action `WorkflowConditions` / `DisabledWhen` use a strictly typed declarative AST (`SchemaConditionDto`):
- **Allowed leaf operators (`ConditionOperator`):** `eq`, `neq`, `in`, `notIn`, `isNull`, `isNotNull`, `gt`, `gte`, `lt`, `lte`, `truthy`, `falsy`
- **Logical combinators:** `all` (`AND` list of leaf clauses) and `any` (`OR` list of leaf clauses), bounded to depth `<= 2`
- Any unrecognized operator, unknown referenced field name, or script-like token is rejected by `EntitySchemaValidator` at schema load/startup time.

### 2.4 Deep Authorization Pruning Surfaces (`MDM26-S02`)
When a field or capability is unauthorized for the caller (`UserType`, `SuperAdmin`-only rule, `FacilityDefault` Staff-only rule, or missing `readPermission`/`writePermission`):
1. **Unreadable fields** (`readPermission` unmet or `allowedUserTypes` unmet) are **completely removed** (not merely marked `hidden: true`) from:
   - `fields`
   - `views.list.columns`
   - `views.list.searchFields`
   - `filters`
   - `views.list.defaultSort` (reset to primary key or first authorized sortable column if pruned)
   - `views.form.sections[].fields` (empty sections are pruned)
   - `fields[].repeater.fields`
   - `fields[].lookup` (`dependsOnField` references to pruned fields are sanitized)
   - `actions[].workflowConditions` / `disabledWhen` (actions referencing unauthorized fields fail closed and are pruned)
2. **Unwritable fields** (`writePermission` unmet, `SuperAdmin`-only field for non-SuperAdmin, or Client-restricted field such as `Client.slaTier` / `Client.status` / `Client.currency` for `UserType.Client`) are forced `readOnly: true` on the server.
3. **Actions & Endpoints**:
   - Unauthorized `create`, `edit`, `delete`, or custom lifecycle `actions` are removed from `actions[]` AND the corresponding `endpoints.create` / `endpoints.update` / `endpoints.delete` capabilities are cleared when the caller cannot invoke them.
   - For `UserType.Client` on **Operations Policies**: `clientId` is forced `required: true`, `readOnly: true`, `defaultValue: caller.AssignedClientId`, and `policyScope` is locked to `ClientOverride` (preventing `FacilityDefault` submission in UI, backed by `PolicyMasterAuthorization` `403` on the server).

### 2.5 Scoped Caching & `MDM-1.5` Epoch Integration (`MDM26-S03`)
- **Layer 1 (Immutable Base AST Cache):** Parsed & validated base `EntitySchemaDto` templates + code overlays cached by `(normalizedEntityName, schemaVersion, overlayBundleRevision)` in `IMemoryCache` (immutable deep-cloned before pruning).
- **Layer 2 (Scoped Effective ETag & Epoch Verification):**
  - Queries `IConfigurationConsistencyService.GetAuthoritativeEpochAsync` across:
    - `(ConfigurationScopeType.Global, "GLOBAL")`
    - `(ConfigurationScopeType.Country, effectiveCountryCode)` (when country resolved)
    - `(ConfigurationScopeType.Facility, effectiveFacilityId.ToString("D"))` (when facility resolved)
    - `(ConfigurationScopeType.Client, effectiveClientId.ToString("D"))` (when tenant/client resolved)
  - Computes `ETag` = `SHA-256` over canonical tuple:
    `v2|{entityName}|{schema.Version}|{overlayRevision}|{caller.UserId:D}|{caller.UserType}|{caller.IsSuperAdmin}|{sortedRolesCsv}|{sortedPermsCsv}|{countryCode}|{effectiveFacilityId}|{effectiveClientId}|epochs={globalEpoch}:{countryEpoch}:{facilityEpoch}:{clientEpoch}`.

---

## 3. Authoritative Master-Data Entity, API & Permission Inventory (`MDM26-M01`)

### 3.1 Group 1 — Global & Platform (`module: "Global & Platform"`)

| Schema Name | Route | List Endpoint & Shape | Detail / Write Endpoints | PK (`Type`) | Concurrency Contract | Read Auth | Write Auth & Governance |
|---|---|---|---|---|---|---|---|
| `CountryProfile` | `/app/admin/countries` | `GET /api/v1/reference/countries` (`Array`) | `GET .../countries/{id}` (**Read-Only**) | `countryCode` (`string`) | `seedVersion` (RO) | Staff (`global:reference:view` \| `facilities:view`) | Immutable platform seed — **no CRUD** |
| `CurrencyMaster` | `/app/admin/currencies` | `GET /api/v1/currencies` (`Array`) | `GET /api/v1/currencies/{id}` (**Read-Only**) | `currencyCode` (`string`) | `seedVersion` (RO) | Staff (`global:reference:view` \| `facilities:view`) | Immutable ISO-4217 seed — **no CRUD** |
| `TimeZoneProfile` | `/app/admin/timezones` | `GET /api/v1/reference/timezones` (`Array`) | None (**Read-Only**) | `timeZoneId` (`string`) | None | Staff (`global:reference:view` \| `facilities:view`) | Immutable IANA seed — **no CRUD** |
| `UomDefinition` | `/app/admin/uom` | `GET /api/v1/uom/definitions` (`Array`) | None (**Read-Only**) | `uomCode` (`string`) | None | Staff (`global:reference:view` \| `items:view`) | Immutable UN/ECE Rec 20 seed — **no CRUD** |
| `LegalEntity` | `/app/admin/legal-entities` | `GET /api/v1/legal-entities` (`Array`) | `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}` | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | Staff (`global:legal-entities:view` \| `manage`) | Staff `global:legal-entities:manage`; `legalCode` immutable on edit |
| `CountryCompliancePolicy` | `/app/admin/compliance-policies` | `GET /api/v1/compliance-policies` (`Array`) | `GET/{id}`, `POST` (Draft), `POST/{id}/approve` | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | Staff (`global:compliance:view` \| `manage`) | Staff `global:compliance:manage`; Draft -> Approve only (no PUT/DELETE) |
| `FxRate` | `/app/admin/fx-rates` | `GET /api/v1/fx-rates` (`Array`) | `GET/{id}`, `POST` (Draft), `POST/{id}/approve`, `POST/{id}/void` (requires `voidReason`) | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | Staff (`global:fx-rates:view` \| `manage`) | Staff `global:fx-rates:manage`; immutable history (PUT/DELETE prohibited) |
| `HolidayCalendar` | `/app/admin/holiday-calendars` | `GET /api/v1/calendars/holidays` (`Array`) | `POST`, `PUT/{id}` (`expectedConfigRevision` **required**), `PATCH/{id}/deactivate` | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` (required) | Staff (`facilities:view` \| `global:compliance:view`) | National/Regional: `global:compliance:manage`; Facility: `facilities:manage` |
| `FacilityCalendar` | `/app/admin/facility-calendars` | `GET /api/v1/calendars/facilities/{facilityId}` (`Array`) | `POST /api/v1/calendars/facilities/{facilityId}` (effective-dated supersede upsert) | `id` (`Guid`) | `configRevision` -> `expectedSupersedeRevision` | Staff (`facilities:view`) | Staff `facilities:manage` (assigned facility or `SuperAdmin`) |

### 3.2 Group 2 — Warehouse Master (`module: "Warehouse Master"`)

| Schema Name | Route | List Endpoint & Shape | Detail / Write / Sub-Actions | PK (`Type`) | Concurrency Contract | Read Auth | Write Auth & Governance |
|---|---|---|---|---|---|---|---|
| `Facility` | `/app/admin/facilities` | `GET /api/v1/facilities` (`Array`) | `GET/{id}`, `POST` (`SuperAdmin` only), `PUT/{id}` + `FacilityActiveSwitcher` | `id` (`Guid`) | Advisory lock | `facilities:view` (Staff & Client) | Create: `SuperAdmin` only; Edit: Staff `facilities:manage`; `facilityCode` immutable |
| `WarehouseZone` | `/app/admin/zones` | `GET /api/v1/warehouse-zones` (`PagedResult`, `search`) | `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status` | `id` (`Guid`) | `configRevision` (RO) | Staff (`facilities:zones:view` \| `facilities:view`) | Staff (`facilities:zones:manage` \| `facilities:manage`); `zoneCode` immutable; `allowedHazardClassesCsv` required when `isHazmatApproved` |
| `Location` | `/app/admin/locations` | `GET /api/v1/locations` (`PagedResult`, `search`) | `GET/{id}` (`LocationDetailDto`), `POST`, `PUT/{id}`, `PATCH/{id}/status` (`Active\|Inactive\|Decommissioned`), `POST/{id}/lock` (requires `reasonCode`), `POST/{id}/unlock`, + `LocationProfilesWidget` (`storage-profile`, `operational-profile`, `equipment-requirements`) | `id` (`Guid`) | `configRevision` (RO) | Staff (`facilities:locations:view` \| `facilities:view`) | Staff (`facilities:locations:manage` \| `facilities:manage`); `locationCode` & `barcode` immutable; `TreeSelect` via `/api/v1/locations/tree`; `maxConcurrentSessions = 1`; `isMandatory = false` |
| `LocationHierarchyRule` | `/app/admin/location-hierarchy-rules` | `GET /api/v1/location-hierarchy-rules` (`Array`) | `PUT /api/v1/location-hierarchy-rules` (upsert) | `id` (`Guid`) | `configRevision` (RO) | Staff (`facilities:locations:view` \| `facilities:view`) | Facility rule: Staff `facilities:locations:manage`; Global rule (`facilityId=null`): `SuperAdmin` only |
| `DockDoor` | `/app/admin/dock-doors` | `GET /api/v1/dock-doors` (`PagedResult`, `searchTerm`) | `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status` | `id` (`Guid`) | `configRevision` (RO) | Staff (`facilities:dock-doors:view` \| `facilities:view`) | Staff (`facilities:dock-doors:manage` \| `facilities:manage`); `doorNumber` immutable |
| `WarehouseEquipment` | `/app/admin/equipment` | `GET /api/v1/warehouse-equipment` (`PagedResult`, `search`) | `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status` (`Active\|Maintenance\|OutOfService\|Retired`) | `id` (`Guid`) | `configRevision` (RO) | Staff (`facilities:equipment:view` \| `facilities:view`) | Staff (`facilities:equipment:manage` \| `facilities:manage`); `equipmentCode` immutable |
| `PackagingMaterial` | `/app/admin/packaging-materials` | `GET /api/v1/packaging-materials` (`PagedResult`, `search`) | `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status` | `id` (`Guid`) | `configRevision` (RO) | Staff (`facilities:packaging-materials:view` \| `facilities:view`) | Staff (`facilities:packaging-materials:manage` \| `facilities:manage`); `code` immutable |

### 3.3 Group 3 — Client & Partner Master (`module: "Client & Partner Master"`)

| Schema Name | Route | List Endpoint & Shape | Detail / Write / Sub-Actions | PK (`Type`) | Concurrency Contract | Read Auth | Write Auth & Governance |
|---|---|---|---|---|---|---|---|
| `Client` | `/app/admin/clients` | `GET /api/v1/clients` (`PagedResult`, `searchTerm`) | `GET/{id}`, `POST` (+ `contacts` repeater), `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}` | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | `clients:view` (Staff & own Client) | Create/Status/Delete: `SuperAdmin` only; Edit: `SuperAdmin` or owning `Client` (company/billing address only) |
| `ClientContact` | `/app/admin/client-contacts` | `GET /api/v1/clients/{clientId}/contacts` (`Array`) | `POST`, `PUT/{id}`, `DELETE/{id}` | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | `clients:view` | `clients:edit` (`SuperAdmin` or owning `Client`; facility Staff RO) |
| `ClientFacilityAccess` | `/app/admin/client-facility-access` | `GET /api/v1/clients/{clientId}/facilities` (`Array`) | `POST` (Grant), `PATCH .../{facilityId}/status` (Revoke / Activate / Set Primary) | `facilityId` (`Guid` route key; `id: int` row) | `configRevision` -> `expectedConfigRevision` | `clients:view` \| `clients:manage-access` | Staff-only `clients:manage-access` (`SuperAdmin` any facility; Staff own `AssignedFacilityId`) |
| `ClientOperationalPreference` | `/app/admin/client-preferences` | `GET /api/v1/clients/{clientId}/preferences` (`Array`) | `PUT /api/v1/clients/{clientId}/preferences` (Upsert), `DELETE .../{id}`, `GET .../effective/{facilityId}` | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | `clients:view` \| `clients:manage-preferences` | Staff-only (`clients:manage-preferences` \| `clients:edit`); ClientDefault (`facilityId=null`) `SuperAdmin` only |
| `Customer` | `/app/admin/customers` | `GET /api/v1/customers` (`PagedResult`, `searchTerm`, `clientId`) | `GET/{id}`, `POST` (+ `addresses` repeater), `PUT/{id}`, `PATCH/{id}/status`, + `CustomerAddressesWidget` (`POST/PUT/DELETE .../addresses`) | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | `customers:view` \| `outbound:orders:view` \| `clients:view` | `customers:create` / `customers:edit` \| `clients:edit`; `customerCode` immutable |
| `Supplier` | `/app/admin/suppliers` | `GET /api/v1/suppliers` (`PagedResult`, `searchTerm`, `clientId`) | `GET/{id}`, `POST` (+ `contacts` repeater), `PUT/{id}`, `PATCH/{id}/status`, + `SupplierContactsWidget` (`POST/PUT/DELETE .../contacts`) | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | `inbound:suppliers:view` \| `clients:view` | `inbound:suppliers:create` / `inbound:suppliers:edit` \| `clients:edit`; `supplierCode` immutable |

### 3.4 Group 4 — Item & Catalog Master (`module: "Item & Catalog Master"`)

| Schema Name | Route | List Endpoint & Shape | Detail / Write / Sub-Actions | PK (`Type`) | Concurrency Contract | Read Auth | Write Auth & Governance |
|---|---|---|---|---|---|---|---|
| `Item` | `/app/admin/items` | `GET /api/v1/items` (`PagedResult`, `searchTerm`) | `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`, + `ItemChildrenWidget` (`barcodes`, `packaging-units`, `categories`) | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | `items:view` (Staff & own Client) | `items:create` / `items:edit` / `items:delete`; `sku` immutable; `isSerialized` locked `false` |
| `ItemCategory` | `/app/admin/item-categories` | `GET /api/v1/item-categories?includeInactive=true` (`Array`) | `GET/{id:int}`, `POST`, `PUT/{id:int}`, `PATCH/{id:int}/status`, `DELETE/{id:int}` | `id` (`int`) | `configRevision` -> `expectedConfigRevision` | `items:view` | **`SuperAdmin` + `items:edit`/`items:delete` ONLY**; `TreeSelect` on `parentCategoryId` |
| `ItemBarcode` | `/app/admin/item-barcodes` | `GET /api/v1/items/{itemId}/barcodes` (`Array`, scoped by `clientId` -> `itemId`) | `POST`, `PATCH .../{id}/primary`, `DELETE .../{id}` | `id` (`Guid`) | None | `items:view` | `items:edit` |
| `PackagingUnit` | `/app/admin/packaging-units` | `GET /api/v1/items/{itemId}/packaging-units` (`Array`, scoped by `clientId` -> `itemId`) | `POST`, `PUT .../{id}`, `DELETE .../{id}` (base `Each` protected) | `id` (`Guid`) | `configRevision` -> `expectedConfigRevision` | `items:view` | `items:edit` |

### 3.5 Group 5 — Operations Policies (`module: "Operations Policies"`)

All 8 policy masters return **raw JSON arrays (`T[]`)** on list endpoints and enforce `PolicyMasterAuthorization` (`FacilityDefault` = Staff-only with `clientId: null`; `ClientOverride` = Staff or owning Client with `clientId != null`).

| Schema Name | Route | List / CRUD Endpoints | Effective Policy Inspector | Supported Mode Constraints | Read / Write Permissions |
|---|---|---|---|---|---|
| `AllocationPolicy` | `/app/admin/policies/allocation` | `/api/v1/outbound/allocation-policies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | `GET .../effective?facilityId=&clientId=&itemId=` (`404` when none) | `FIFO \| FEFO \| Manual`; `clientId` & `facilityId` immutable on edit | `outbound:orders:view` / `outbound:orders:manage` |
| `PutawayStrategyRule` | `/app/admin/policies/putaway` | `/api/v1/putaway/strategies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | `GET .../effective?facilityId=&clientId=&itemId=` (`404` when none) | Active rules returned on list; `preferredZoneId` scoped to `facilityId` | `inbound:putaway:rules` / `inbound:putaway:rules` |
| `PickingPolicy` | `/app/admin/policies/picking` | `/api/v1/outbound/picking-policies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | `GET .../effective?facilityId=&clientId=&itemId=` (`200` w/ fallback) | `pickingMethod = Discrete` **ONLY**; `routeMode = Serpentine \| ZoneSequential` **ONLY**; scan flags locked `true` | `outbound:tasks:view` / `outbound:tasks:manage` |
| `SlottingPolicy` | `/app/admin/policies/slotting` | `/api/v1/analytics/slotting/policies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | `GET .../policies/active?facilityId=&clientId=&zoneId=` (`200` w/ fallback) | Edit payload restricted to `UpdateSlottingPolicyRequest` fields (`1..500` relocations, `minZ < maxZ`) | `analytics:slotting:view` / `analytics:slotting:manage` |
| `ProductAffinityPolicy` | `/app/admin/policies/affinity` | `/api/v1/analytics/affinity-policies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | *(Not supported by backend — omitted)* | `clientId` & `facilityId` immutable on edit | `analytics:slotting:view` / `analytics:slotting:manage` |
| `WavePolicy` | `/app/admin/policies/wave` | `/api/v1/outbound/wave-policies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | `GET .../effective?facilityId=&clientId=` (`204` when none) | `pickingMethod = Discrete` **ONLY**; if `allowedWaveType` set, must match `defaultWaveType` | `outbound:waves:view` / `outbound:waves:manage` |
| `ReplenishmentPolicy` | `/app/admin/policies/replenishment` | `/api/v1/inventory/replenishment-policies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | `GET .../effective?facilityId=&clientId=&itemId=` (`204` when none) | `min <= trigger <= max`; `itemId` requires `clientId != null`; `replenishmentQty` required for `FixedQty`/`RoundUpToMultiple` | `inventory:view` / `inventory:transfer` |
| `CycleCountPolicy` | `/app/admin/policies/cycle-count` | `/api/v1/inventory/cycle-count-policies` (`GET`, `GET/{id}`, `POST`, `PUT/{id}`, `PATCH/{id}/status`, `DELETE/{id}`) | `GET .../effective?facilityId=&clientId=&zoneId=&itemId=&countType=` (`204` when none) | `requireSupervisorApproval` and `allowAutoReconcileWithinTolerance` cannot both be `true`; `itemId` requires `clientId != null` | `inventory:view` / `inventory:adjust` |

---

## 4. Frontend Engine v2 Specification (`MDM26-U01`–`MDM26-U04`, `MDM26-N01`, `MDM26-A01`)

### 4.1 Scope-Aware Schema Cache (`schemaService.ts`)
- **In-memory only** (`Map` — never persisted to `localStorage`/`sessionStorage`).
- **Cache Key:** `${userId}:${userType}:${tenantId ?? 'none'}:${facilityId ?? 'none'}:${countryCode ?? 'none'}:${sortedRoles}:${sortedPermissions}::${entityName.toLowerCase()}`.
- **Registry Cache Key:** Same scope prefix + `::__registry__`.
- **Conditional Revalidation (`ETag` / `If-None-Match`):** Stores `{ schema, etag }` per scoped key; sends `If-None-Match` when revalidating; on `304 Not Modified`, returns cached `schema`; on `200 OK`, replaces `{ schema, etag }`.
- **Invalidation Hooks:**
  - Cleared on `login()`, `logout()`, passive `401` session expiry (`tokenManager.subscribeAuth`), account/role/permission reload, and `FacilityContext` `setActiveFacility` switch.
  - Deduplicates identical in-flight requests per scoped key and discards responses if scope generation changed mid-flight.
  - Fails closed on `401`/`403`/`404`/`5xx` — never falls back to bundled fixtures in production.

### 4.2 Generic `DynamicEntityPage.tsx` & API Adapter Layer
- Eliminates all `entityName === 'client'` branching and hardcoded Client modal copy.
- Supports declarative endpoint templates (`/api/v1/clients/{clientId}/contacts`, `/api/v1/items/{itemId}/barcodes`, `/api/v1/calendars/facilities/{facilityId}`) resolved from active facility / selected scope / parent context.
- Handles **both** `PagedResult<T>` (`listResponseMode: 'paged'`, server-side paging/sorting/filtering) and raw `T[]` (`listResponseMode: 'array'`, client-side search/filter/sort/paging over the complete authorized dataset without double-paginating).
- Prevents editing until `GET {endpoints.get}` finishes loading authoritative detail data; resets modal/drawer state on entity or facility/tenant switch; blocks duplicate submissions.
- Serializes **only** allowlisted writable fields for the current operation (`create` vs `edit` — honoring `createOnly`, `immutableOnEdit`, `editWritableFields`, omitted vs explicit `null`, and never generating `Guid.Empty`).
- Includes an integrated **Effective Policy Inspector** panel/modal when `schema.effectiveEndpoint` is present (supporting facility, client, zone, item, and count-type query inputs, and distinguishing `ClientOverride`, `FacilityDefault`, ephemeral system fallback, and `204`/`404` unconfigured states).

### 4.3 `DynamicForm.tsx` v2, Child Sub-Resources & Concurrency UX
- **Field Types:** `string`, `text`, `code`, `integer`, `decimal`, `boolean`, `select`, `badge`, `currency`, `uom`, `email`, `phone`, `date`, `datetime`, `time`, `lookup`, `treeselect`, `repeater`, and allowlisted `customWidget` (`FacilityActiveSwitcher`, `LocationProfilesEditor`, `CustomerAddressesEditor`, `SupplierContactsEditor`, `ItemSubResourcesEditor`).
- **Numeric Precision & Nullability:** Compares numeric values (not string lengths) for `min`/`max`; preserves `0`, `false`, `null`, and empty optional numeric fields (`null` instead of `0`); renders `step`, `precision`/`scale`, `unitSuffix`, and `tabular-nums`.
- **Lookups, Cascading Resets & `TreeSelect`:**
  - Fetches live authorized reference endpoints (`Countries`, `Divisions`, `Currencies`, `TimeZones`, `UOM`, `Facilities`, `WarehouseZones`, `Locations` tree, `Clients`, `Items`, `ItemCategories`) with `AbortController` race protection.
  - Clears/revalidates dependent child fields when parent changes (`Country -> Division`, `Facility -> Zone -> ParentLocation`, `Client -> Item`).
  - `TreeSelect` renders arbitrary-depth trees (`Location` and `ItemCategory`), excluding self, all descendants, decommissioned nodes, and foreign-facility nodes.
- **Date, Timezone & Bikram Sambat Dual Display:** Uses `formatters.ts` and `bikramSambat.ts` with active facility IANA timezone and dual BS calendar preview when `countryCode === 'NP'` or `timeZone === 'Asia/Kathmandu'`, while transmitting canonical ISO-8601 UTC / `YYYY-MM-DD` strings to the API.
- **Concurrency & Validation Feedback (`MDM26-U04`):**
  - Sends `expectedConfigRevision` / `expectedSupersedeRevision` **only** where declared in `schema.concurrency` (never fabricates unsupported `If-Match` claims).
  - Maps `400`/`422` `ProblemDetails.errors` (case-insensitive camelCase field matching) directly to inline field errors + form banner, focusing the first invalid control (`aria-invalid="true"`).
  - On `409 Conflict`, preserves the user's unsaved form values, displays a clear conflict alert with **"Reload Latest Record"**, and requires explicit user review before retrying.

### 4.4 Accessibility & Multi-Viewport Responsive Guarantee (`MDM26-A01`)
- Sortable table headers place `<button type="button">` inside `<th aria-sort="...">`.
- Stable primary-key row keys (`row[schema.primaryKey]`, zero `Math.random()`).
- Unique modal/drawer `aria-labelledby` IDs via `useId()`, `aria-required`, `aria-invalid`, `aria-describedby` error messages, and sticky form action footers.
- Responsive card layout at `<= 768px` (`375px` mobile and `320px` narrow mobile) with zero horizontal document overflow (`document.documentElement.scrollWidth <= window.innerWidth`) across `1440px`, `768px`, `375px`, and `320px`.
