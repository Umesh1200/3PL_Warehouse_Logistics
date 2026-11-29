# MDM-2.2 — Consolidated Acceptance Remediation Report (R01–R03)

**Workstream:** Nexus3PL Enterprise Master Data Management (MDM-2)  
**Stage:** MDM-2.2 — Client, Customer & Supplier Master Data Remediation  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Baseline:** `aa5cdd234bc6806fdefffac62b94163f0ea0a4d9`  
**Migrations:**
- Preserved: `20261128061719_MDM2_2_ClientCustomerSupplierAndPreferences`
- Additive Remediation: `20261129071901_MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints`

---

## 1. Root Causes & Architectural Corrections (R01–R03)

### MDM22-R01 — Authorization, Tenant Isolation & Composite Tenant Foreign Keys (P0)
- **Root Causes Found:**
  1. `PartnerMasterAuthorization` contained an empty-database bypass (`!await _context.Users.AnyAsync()`), allowing unseeded environments to skip DB-authoritative role/permission checks.
  2. `PartnerMasterAuthorization` treated all `ClientFacilityAccess` checks identically for reads and mutations, failing to block mutations when facility access was `Revoked` or `Pending` while preserving historical reads.
  3. Client permission checks included a fail-open `caller.Permissions.Count > 0` guard, allowing permissionless `UserType.Client` callers through.
  4. Missing `400 BadRequest` conflict validation across `CustomersController`, `SuppliersController`, and partner handlers when route/query/header identifiers conflicted with request body identifiers (`clientId`, `customerId`, `addressId`, `supplierId`, `contactId`, `X-Tenant-Id`, `X-Facility-Id`).
  5. Facility-scoped Staff could mutate client-wide administrative entities (`Client`, `ClientContact`, `ClientDefault` preferences) without `SuperAdmin`.
  6. `customer_addresses` and `supplier_contacts` lacked composite `(client_id, customer_id)` / `(client_id, supplier_id)` foreign keys, allowing cross-tenant parent references at the database layer.
- **Corrections Applied:**
  - `PartnerMasterAuthorization.cs`: Removed empty-DB bypass and fail-open `Permissions.Count > 0` check; introduced `PartnerAccessMode.Read` vs `PartnerAccessMode.Mutate` (requiring `FacilityAccessStatus.Active` for Staff mutations); added `EnsureNoConflictingIdentifiers`.
  - Controllers & Handlers (`CustomersController.cs`, `SuppliersController.cs`, `GetClientsQuery.cs`, `GetClientByIdQuery.cs`, `ClientContactsHandlers.cs`, `ClientFacilityAccessHandlers.cs`, `CustomerHandlers.cs`, `GetSuppliersQuery.cs`, `CreateSupplierCommand.cs`, `SupplierLifecycleAndContactHandlers.cs`): Wired `PartnerAccessMode.Read` vs `Mutate`, explicit `allowedClientPermissions`, header/route/query/body conflict `400` rejections, and `SuperAdmin` enforcement for client-wide mutations.
  - EF Core Configurations & Additive Migration (`CustomerConfiguration.cs`, `CustomerAddressConfiguration.cs`, `SupplierConfiguration.cs`, `SupplierContactConfiguration.cs`, `20261129071901_MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints.cs`): Added composite unique constraints `(client_id, customer_id)` and `(client_id, supplier_id)` and composite foreign keys with `DeleteBehavior.Restrict`.

### MDM22-R02 — Authoritative Lifecycle, Shared Concurrency Locks & Complete Operational Consumer Guards (P0)
- **Root Causes Found:**
  1. `UpdateClientCommand` allowed commercial/lifecycle fields (`Status`, `SlaTier`, `Currency`, `BusinessClassification`, `TaxRegistrationNumber`) to be altered by non-`SuperAdmin` / self-service callers and did not enforce `Terminated` immutability.
  2. Operational commitment handlers (`CreatePurchaseOrderCommand`, `CreateAsnCommand`, `CreateOutboundOrderCommand`, `ImportOutboundOrdersBulkCommand`, `StartReceivingSessionCommand`) did not uniformly enforce active `Client`, active `Facility`/`DestinationFacility`, active `ClientFacilityAccess`, and active `Customer`/`Supplier` under a shared advisory lock against concurrent lifecycle mutations.
  3. `PartnerMasterDependencyGuard` omitted open `ReceivingSessions`, `ReturnAuthorizations`, `ReturnShipments`, `CycleCountItems`, and transfer `OutboundOrders.DestinationFacilityId`.
- **Corrections Applied:**
  - `CreateClientCommand.cs`, `UpdateClientCommand.cs`, `DeactivateClientCommand.cs`: Enforced `Enum.IsDefined`, `Terminated` immutability, self-service commercial field protection, and `SuperAdmin` requirement for status transitions.
  - `IApplicationDbContext.cs` & `ApplicationDbContext.cs`: Added `ExecuteWithOperationalCommitmentLockAsync`, acquiring deterministic PostgreSQL advisory locks in strict order: `CLIENT_LIFECYCLE` -> `FACILITY_LIFECYCLE` -> `CLIENT_FACILITY_ACCESS`.
  - `OperationalCommitmentGuard.cs`: Centralized active `Client`, active `Facility`/`DestinationFacility`, active `ClientFacilityAccess`, and active `Customer`/`Supplier` validation inside `ExecuteWithOperationalCommitmentLockAsync` across `CreatePurchaseOrderCommand`, `CreateAsnCommand`, `CreateOutboundOrderCommand`, `ImportOutboundOrdersBulkCommand`, and `StartReceivingSessionCommand`.
  - `PartnerMasterDependencyGuard.cs`: Added open `ReceivingSessions`, `ReturnAuthorizations`, `ReturnShipments`, `CycleCountItems`, and `OutboundOrders.DestinationFacilityId` checks.

### MDM22-R03 — Effective Preference Scope, Zone/Dedication Validation & Additive Migration Reconciliation (P1)
- **Root Causes Found:**
  1. `GetEffectiveClientOperationalPreferenceQueryHandler` did not validate active `Client`, active `Facility`, and active `ClientFacilityAccess` during effective preference resolution.
  2. `UpsertClientOperationalPreferenceCommandHandler` did not require `SuperAdmin` for `ClientDefault` preferences or serialize `FacilityOverride` zone/dedication revalidation under `ExecuteWithClientFacilityAccessLockAsync`.
- **Corrections Applied:**
  - `ClientOperationalPreferencesHandlers.cs`: Enforced active `Client`/`Facility`/`ClientFacilityAccess` on effective resolution; enforced `SuperAdmin` for `ClientDefault`; wrapped `FacilityOverride` in `ExecuteWithClientFacilityAccessLockAsync` with `WarehouseZoneType` (`Receiving`/`Staging` for receiving, `ShippingDock`/`Staging` for shipping) and client-dedication validation.

---

## 2. Authoritative RBAC & Lifecycle Matrices

| Surface | Staff (Non-SuperAdmin) | SuperAdmin | Client (Self-Service) |
| :--- | :--- | :--- | :--- |
| `CreateClient`, `DeactivateClient`, `TransitionClientStatus`, `ClientDefault` Preferences | `403 Forbidden` | Allowed | `403 Forbidden` |
| `UpdateClient` | Requires `clients:edit`; commercial/status fields blocked | Full update (except `Terminated` immutable) | Own tenant + `clients:edit`; commercial/status fields blocked |
| `ClientContact` Mutations | Blocked for facility-scoped Staff (`SuperAdmin` required) | Allowed | Own tenant + explicit DB permission |
| `Customer` / `Supplier` Read | Facility-scoped (any historical `ClientFacilityAccess` allowed) | Global | Own tenant + explicit DB permission |
| `Customer` / `Supplier` Mutate | Requires `FacilityAccessStatus.Active` | Allowed | Own tenant + explicit DB permission |
| Operational Writers (PO, ASN, Outbound, Bulk Import, Receiving) | Enforced via `OperationalCommitmentGuard` + shared lock | Enforced via `OperationalCommitmentGuard` + shared lock | Enforced via `OperationalCommitmentGuard` + shared lock |

---

## 3. Operational Writer & Preference Consumer Matrix

### Operational Writers Protected by `ExecuteWithOperationalCommitmentLockAsync`
- `CreatePurchaseOrderCommand` (active `Client`, `Facility`, `ClientFacilityAccess`, optional `Supplier`)
- `CreateAsnCommand` (active `Client`, `Facility`, `ClientFacilityAccess`, optional `Supplier`)
- `CreateOutboundOrderCommand` (active `Client`, `Facility`, `DestinationFacility`, `ClientFacilityAccess`, optional `Customer`)
- `ImportOutboundOrdersBulkCommand` (per-row `CustomerId` ownership + `IsActive` + active `Client`/`Facility`/`ClientFacilityAccess`)
- `StartReceivingSessionCommand` (active `Client`, `Facility`, `ClientFacilityAccess`)

### Preference Scope & Consumer Enforcement
- **Enforced in MDM-2.2:** `GetEffectiveClientOperationalPreferenceQuery` (active Client/Facility/Access resolution), `UpsertClientOperationalPreferenceCommand` (`ClientDefault` `SuperAdmin`-only; `FacilityOverride` zone type + client dedication under `ExecuteWithClientFacilityAccessLockAsync`), `DefaultReceivingStagingLocationId` fallback consumption in `CompleteReceivingSessionCommand`.
- **Schema/Config Ready, Operational Execution Deferred to MDM-2.4+:** `DefaultShippingStagingLocationId`, `DefaultAllocationStrategy`, `DefaultPutawayStrategy`, `RequiresBlindReceiving`, `RequiresQcInspection`, `AutoReleaseWave`, `AllowPartialShipments`.

---

## 4. Migration Reconciliation & Downgrade Limitations

- Additive migration `20261129071901_MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints` runs a fail-closed `DO $$` preflight check confirming zero cross-tenant `customer_addresses` or `supplier_contacts` rows before creating composite PK/UKs `(client_id, customer_id)` / `(client_id, supplier_id)` and composite FKs.
- **Destructive Downgrade Limitation & Backup Requirement:** While `Down()` is reversible and preserves parent rows, dropping composite tenant FKs and composite unique keys removes database-level cross-tenant FK protection. Always take a full PostgreSQL backup (`pg_dump`) prior to executing `Down()` in staging/production.
- **CLI Upgrade Entry Point:** `--migrate-db` (`WebApi/Program.cs`) invokes `Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync`, verified end-to-end in `PG-48`.

---

## 5. Verification Evidence

- **.NET Unit & Security Regression Suite:** `1,489 / 1,489` passed (`0` failed, `0` skipped, `2m 41s`).
- **`Phase73PostgresCheck` Build:** `0` warnings, `0` errors.
- **Frontend Verification:**
  - `npx tsc --noEmit`: `0` errors.
  - `npx vitest run`: `13 / 13` test files, `111 / 111` tests passed (`21.69s`).
  - `npm run build` (`vite build`): clean production bundle (`7.58s`).
  - `npx playwright test --project=chromium`: `34 / 34` passed (`2.3m`).
- **Live PostgreSQL 16 + Redis 7 (`Phase73PostgresCheck` — `PG-1` through `PG-48`):**
  - `PG-42`: Composite tenant FKs reject cross-tenant `customer_addresses` and `supplier_contacts` at DB level.
  - `PG-43`–`PG-47`: Deterministic live PostgreSQL barrier concurrency tests (`ClientFacilityAccess` revocation vs PO/ASN/OutboundOrder, Client restriction, Customer/Supplier deactivation across individual + bulk import).
  - `PG-48`: `--migrate-db` upgrade path (`Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync`) from pre-MDM-2.2 through `20261129071901_MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints`.
  - Executed via GitHub Actions `phase73-postgres-verification.yml` (`rollback-retry` & `.NET Unit & Security Regression Tests`).

---

## 6. Targeted Final Closure Addendum (F01–F02)

**Closure Baseline:** `3520fd16aad80c041d39a7138aa502401a031086`

### F01 — Operational Lifecycle Serialization & Protected Fields
- **Partner Status Serialization:** `SetCustomerStatusCommandHandler` (`CustomerHandlers.cs`) and `SetSupplierStatusCommandHandler` (`SupplierLifecycleAndContactHandlers.cs`) now execute inside `ExecuteWithClientLifecycleLockAsync(clientId, ...)` and revalidate mutation authorization and state inside the lock, serializing cleanly against `ExecuteWithOperationalCommitmentLockAsync` (`CreateOutboundOrderCommand`, `ImportOutboundOrdersBulkCommand`, `CreatePurchaseOrderCommand`, `CreateAsnCommand`).
- **Additional Operational Writers Protected:**
  - `ReturnAuthorizationService.AuthorizeReturnToSenderAsync`: Wrapped new `ReturnAuthorization` creation inside `ExecuteWithOperationalCommitmentLockAsync` + `OperationalCommitmentGuard.ValidateActiveCommitmentAsync`, while leaving `CancelAuthorizationAsync` and `ExpireAuthorizationAsync` unblocked for previously authorized commitments.
  - `ReturnShipmentService.CreateReturnShipmentAsync`: Added pre-carrier fast-fail validation and wrapped post-carrier `ReturnShipment` creation inside `ExecuteWithOperationalCommitmentLockAsync` + `OperationalCommitmentGuard.ValidateActiveCommitmentAsync` (voiding the carrier label on eligibility loss), while preserving idempotent return of existing `ReturnShipmentStatus.Authorized` shipments.
  - `CreateCycleCountCommandHandler`: Added active `Facility` and active `WarehouseZone` enforcement serialized under `ExecuteWithZoneLifecycleLockAsync` (when `ZoneId` is specified) or `ExecuteWithFacilityHierarchyLockAsync` (when facility-wide), without blocking cycle counts of existing physical stock for suspended clients.
- **Self-Service Commercial Field & `Terminated` Preservation:**
  - `UpdateClientCommandHandler`: Preserves existing `BusinessClassification` and `TaxRegistrationNumber` when omitted or `null` by `UserType.Client` callers.
  - `DeactivateClientCommandHandler`: Preserves `ClientStatus.Terminated` on soft-deletion instead of overwriting it with `ClientStatus.Suspended`.

### F02 — Preference & Zone Lifecycle Consistency
- **Deterministic Lock Ordering:** `UpsertClientOperationalPreferenceCommandHandler` acquires `ExecuteWithClientFacilityAccessLockAsync(clientId, facilityId)` followed by `ExecuteWithZoneLifecycleLockAsync(facilityId, zoneId)` in sorted, deduplicated `ZoneId` order. Global lock DAG: `CLIENT_LIFECYCLE` -> `FACILITY_LIFECYCLE` -> `CLIENT_FACILITY_ACCESS` -> `ZONE_LIFECYCLE`.
- **Zone Dependency Rejection Policy:**
  - `WarehouseInventoryDependencyGuard.EnsureZoneCanBeDeactivatedAsync` rejects zone deactivation (`ZONE_DEACTIVATION_BLOCKED_PREFERENCES`) when active `ClientOperationalPreference` rows reference `DefaultReceivingZoneId` or `DefaultShippingZoneId`.
  - `UpdateWarehouseZoneCommandHandler` rejects incompatible `ZoneType` changes (`ZONE_TYPE_INCOMPATIBLE_WITH_PREFERENCES`) or foreign `DedicatedClientId` assignments (`ZONE_DEDICATION_PREFERENCE_CONFLICT`) when active `ClientOperationalPreference` rows reference the zone.
- **Stale Reference Filtering & Preference Deletion Boundary:**
  - `GetEffectiveClientOperationalPreferenceQueryHandler` validates referenced zones against active, same-facility, type-compatible, and client-compatible `WarehouseZones`, nulling out any stale/inactive/incompatible zone ID in the resolved DTO.
  - `DeleteClientOperationalPreferenceCommandHandler` executes inside `ExecuteWithClientFacilityAccessLockAsync` (facility overrides, revalidating `Active` `ClientFacilityAccess`) or `ExecuteWithClientLifecycleLockAsync` (client defaults, `SuperAdmin`-only).

### Corrected Preference Consumer Matrix (`ClientOperationalPreference`)

| Entity Property | Enforcement Status | Scope & Notes |
| :--- | :--- | :--- |
| `DefaultReceivingZoneId` | **Enforced (MDM-2.2)** | Validated against `WarehouseZoneType.Receiving` / `Staging` and client dedication under `ZONE_LIFECYCLE` lock; filtered on effective resolution |
| `DefaultShippingZoneId` | **Enforced (MDM-2.2)** | Validated against `WarehouseZoneType.ShippingDock` / `Staging` and client dedication under `ZONE_LIFECYCLE` lock; filtered on effective resolution |
| `RequireAsnBeforeReceiving` | **Deferred to MDM-2.4** | Persisted and returned in effective preference DTO; operational enforcement deferred to MDM-2.4 policy engine |
| `AllowPartialShipments` | **Deferred to MDM-2.4** | Persisted and returned in effective preference DTO; operational enforcement deferred to MDM-2.4 policy engine |
| `RequireQcInspectionOnReturns` | **Deferred to MDM-2.4** | Persisted and returned in effective preference DTO; operational enforcement deferred to MDM-2.4 policy engine |
| `AllowLotMixingInLocation` | **Deferred to MDM-2.4** | Persisted and returned in effective preference DTO; operational enforcement deferred to MDM-2.4 policy engine |
| `DefaultOrderPriority` | **Deferred to MDM-2.4** | Persisted and returned in effective preference DTO; operational enforcement deferred to MDM-2.4 policy engine |

### Migration & CLI Upgrade Limitations
- Downgrading the original MDM-2.2 migration (`20261128061719_MDM2_2_ClientCustomerSupplierAndPreferences`) removes all newly introduced MDM-2.2 fields and tables (`client_operational_preferences`, `customer_addresses`, `supplier_contacts`, and added columns on `clients`, `client_contacts`, `client_facility_access`, `customers`, `suppliers`). Take a full database backup before executing `Down()` in any environment.
- `PG-48` verifies the `--migrate-db` upgrade workflow at the **service level** (`Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync`) against live PostgreSQL 16 rather than spawning a separate `WebApi --migrate-db` OS process.

### F01–F02 Verification Evidence
- **Live PostgreSQL 16 Concurrency Barrier Tests (`PG-49`–`PG-53` in `Mdm22PostgresCheck`):**
  - `PG-49`: `SetCustomerStatusCommandHandler(false)` vs `CreateOutboundOrderCommandHandler` (`Barrier(2)`, independent `DbContext`s, persisted `IsActive == false` & order existence invariant).
  - `PG-50`: `SetCustomerStatusCommandHandler(false)` vs `ImportOutboundOrdersBulkCommandHandler` (`Barrier(2)`, independent `DbContext`s, persisted invariant).
  - `PG-51`: `SetSupplierStatusCommandHandler(false)` vs `CreatePurchaseOrderCommandHandler` and `CreateAsnCommandHandler` (`Barrier(2)`, independent `DbContext`s, persisted invariant).
  - `PG-52`: `TransitionClientStatusCommandHandler(Suspended)` vs `CreatePurchaseOrderCommandHandler` (`Barrier(2)`, mutually exclusive serialization).
  - `PG-53`: `UpsertClientOperationalPreferenceCommandHandler` vs `UpdateWarehouseZoneStatusCommandHandler(false)` and `UpdateWarehouseZoneCommandHandler` (`DedicatedClientId` conflict) (`Barrier(2)`, mutually exclusive serialization).
- **.NET Unit & Security Suite:** `1,490 / 1,490` passed (`0` failed, `0` skipped, `2m 43s`), including `F01_F02_Closure_SelfServiceNullFields_TerminatedDelete_CycleCountGuards_AndStalePreferenceFiltering`.
- **`Phase73PostgresCheck` Build:** `0` warnings, `0` errors.
- **Frontend Verification:** `tsc --noEmit` (`0` errors), `Vitest` (`111 / 111`, `27.84s`), `Vite build` (`11.55s`), `Playwright Chromium` (`34 / 34`, `2.5m`).
