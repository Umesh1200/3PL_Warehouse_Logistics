# Post-MDM-2 — Remaining Execution Roadmap & Planning Reconciliation

- **Baseline:** `6e244daaf316f4cf12004ac9983bcdee981855f2` (Verified Implementation `e92353450f72646497d0ac4a254886576bfd8257`, [CI Run #47039899133](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47039899133))
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Status:** **MDM-3.2 ACCEPTED & CLOSED — AWAITING AUTHORIZATION FOR MDM-3.3**
- **Preserved Closed Baselines:** `MDM-0`, `MDM-1`, `MDM-2` (`MDM-2.0`–`MDM-2.7`), `MDM-3.1` (`946a8ab0d4a1f28a6fadae92639754a5f96066dc`, [CI Run #47073674451](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47073674451): `.NET` `1,543/1,543`, `PG-118`, `Live Playwright` `2/2`), `MDM-3.2` (`5091979e9ca9d9078a80f7b84b9b6f89a92d6169`, [CI Run #47258955045](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47258955045): `.NET` `1,548/1,548`, `PG-119` including concurrent invoice approval vs tax-rule mutation, `Live Playwright` `2/2`), `Phase 6.5`–`6.8`, `Phase 7.1`–`7.3`, `Phase 7.4.1`–`7.4.6`

---

## 1. Roadmap Reconciliation Summary

### 1.1 Closed & Reusable Baseline
- **MDM-0 (`MDM-0.1`–`MDM-0.5`):** Stabilization, `ShippingLabelService` facility origin, `/api/v1/storage/download`, `InvoiceSequence` advisory locking, policy wiring, and `Phase 7.4.6` portable audit/scroll fixes (`P746-N01`, `P746-N02`) are **closed**.
- **MDM-1 (`MDM-1.1`–`MDM-1.6`):** `CountryProfile`, `TimeZoneProfile`, `CurrencyMaster`, `AdministrativeDivision`, `LegalEntity`, `UomDefinition`, `FacilityCalendar`/`HolidayCalendar`, `ConfigurationScopeEpoch` + `ConfigurationInvalidationEvent` + Redis 7 L1/L2 cache invalidation, and country normalization quarantine are **closed**.
- **MDM-2 (`MDM-2.0`–`MDM-2.7`):** Warehouse/Zone/Location/Profile/Equipment, Client/Customer/Supplier/Access, Item/Category/Packaging/Barcode, all 8 operational policy masters + enforcement, ADR-007 v2 metadata-driven Admin UI, and dual-facility security/operational/UI acceptance (`1,540` .NET tests, `PG-1`–`PG-117`, `122` Vitest, `36` mocked Playwright, `2` live Playwright) are **closed**.
- **Phase 7.1–7.4.6:** Core shell, auth, receiving, putaway, stock on hand, outbound orders, pick waves, RF picking, packing/3D cartonization/labels, shipment consolidation/dispatch, carrier tracking/returns, and the Phase 7.4.6 visual/a11y audit are **closed**.

### 1.2 Reconciled Remaining Workstreams
1. **MDM-3 (Financial, Tax & Billing — Divided into 7 Independent Stages):**
   - **`MDM-3.1`**: Financial & Tax Master Foundations (`TaxJurisdiction`, `TaxRateRule`, `ClientTaxProfile`) — *independent of `TD-01`*.
   - **`MDM-3.2`**: Tax Resolution Engine & Immutable Financial Snapshots (`Invoice`, `OutboundOrderLine`, `Shipment`, `BillOfLading`).
   - **`MDM-3.3`**: Billing & Rate Card APIs (exposing existing `Services/Billing/*` services).
   - **`MDM-3.4`**: Invoicing, Payment & Locked Sequencing (`InvoicesController`, `PaymentsController`, `LegalEntity`/tax wiring).
   - **`MDM-3.5`**: CBMS Readiness & Statutory Queue Tracking (conditional CBMS queue state without external connectors).
   - **`MDM-3.6`**: Billing & Tax Frontend (`/app/billing` workbench + tax master administration).
   - **`MDM-3.7`**: MDM-3 Consolidated Acceptance Gate.
2. **Deferred `TD-01` (`StockOnHand` Handling-Unit Uniqueness Migration):**
   - Separated from `MDM-3.1` into its own standalone operational schema stage **`TD-01`** (can be executed independently prior to `MDM-6` / `Phase 8`).
3. **MDM-4 (Carrier, Zone, Rate & Fleet Masters):** **`MDM-4.1`** (Carrier/Service/Zone/Rate + `ICarrierAdapterFactory`) and **`MDM-4.2`** (Fleet/Driver/DispatchPolicy + conditional VCTS).
4. **MDM-5 (Integration Hub, Vault & Connectors):** **`MDM-5.1`** (Integration Hub core, KMS `VaultedCredential`, Outbox/DLQ) and **`MDM-5.2`** (Approved external carrier/statutory/ERP connectors, gated on `D2`/`D5`).
5. **Mandatory vs. Optional Frontend Reconciliation:**
   - **Mandatory Production Frontend:** `MDM-3.6` (`/app/billing` + tax masters), `MDM-4` Admin UI (Carrier/Zone/Rate/Fleet/Driver + conditional VCTS in Dispatch Board), `MDM-5` Integration/Outbox DLQ Admin UI, and `MDM-6` multi-viewport audit.
   - **Optional Frontend Enhancements:** `Phase 7.5` (Analytics, Profitability, Monitoring & Decision Intelligence UI consuming closed Phase 6.5–6.7 APIs) and `TD-06` (`ResizeObserver` scroll-hint polish).
6. **MDM-6 & Phase 8:** `MDM-6` Consolidated Multi-Country Audit & Closure Gate, followed strictly by `Phase 8` Deployment & Production Readiness.

---

## 2. Dependency Flowchart

```mermaid
flowchart LR
    B["Closed Baseline (MDM-2 + Phase 7.4.6)"] --> M31["MDM-3.1: Tax Masters (Mandatory)"]
    M31 --> M32["MDM-3.2: Tax Resolution & Snapshots (Mandatory)"]
    M32 --> M33["MDM-3.3: Billing & Rate Card APIs (Mandatory)"]
    M33 --> M34["MDM-3.4: Invoicing & Payments (Mandatory)"]
    M34 --> M35["MDM-3.5: CBMS Readiness (Mandatory)"]
    M35 --> M36["MDM-3.6: Billing & Tax Frontend (Mandatory)"]
    M36 --> M37["MDM-3.7: MDM-3 Acceptance Gate (Mandatory)"]

    B --> TD01["TD-01: StockOnHand HU Uniqueness Migration (Mandatory Pre-Phase 8)"]
    B --> M41["MDM-4.1: Carrier, Zone & Rate Masters (Mandatory)"]
    M41 --> M42["MDM-4.2: Fleet, Driver & Conditional VCTS (Mandatory)"]
    B --> M51["MDM-5.1: Integration Hub, KMS Vault & DLQ (Mandatory)"]
    M41 --> M52["MDM-5.2: Approved External Connectors (Gated on D2/D5)"]
    M51 --> M52

    M37 --> M6["MDM-6: Consolidated Multi-Country Audit (Mandatory)"]
    TD01 --> M6
    M42 --> M6
    M51 --> M6
    M52 -. "If D2/D5 Approved" .-> M6
    B -. "Optional" .-> P75["Phase 7.5: Analytics & Decision UI (Optional)"]
    M6 --> P8["Phase 8: Deployment & Production Readiness (Mandatory)"]
```

---

## 3. Consolidated Stage Table

| Order | Stage ID & Name | Classification | Dependencies | Complexity | Primary Outcome |
| :---: | :--- | :--- | :--- | :---: | :--- |
| **1** | **`MDM-3.1`**: Financial & Tax Master Foundations | **Mandatory** | Closed `MDM-2` | Small-Medium | `TaxJurisdiction`, `TaxRateRule`, `ClientTaxProfile`, effective-dated non-overlap, RBAC, config sync, additive migration |
| **2** | **`MDM-3.2`**: Tax Resolution & Immutable Snapshots | **Mandatory** | `MDM-3.1` | Small-Medium | Deterministic tax-rate resolver + nullable snapshot columns on `Invoice`, `OutboundOrderLine`, `Shipment`, `BillOfLading` |
| **3** | **`MDM-3.3`**: Billing & Rate Card APIs | **Mandatory** | `MDM-3.2` | Small-Medium | Expose `BillingController` & `RateCardsController` over existing `Services/Billing/*` services |
| **4** | **`MDM-3.4`**: Invoicing, Payments & Locked Sequencing | **Mandatory** | `MDM-3.3` | Medium | `InvoicesController`, `PaymentsController`, locked `InvoiceSequence`, `LegalEntity` + tax calculation wiring |
| **5** | **`MDM-3.5`**: CBMS Readiness & Statutory Queue | **Mandatory** | `MDM-3.4` | Small | Conditional CBMS queue status tracking (without external connector calls) |
| **6** | **`MDM-3.6`**: Billing & Tax Frontend | **Mandatory** | `MDM-3.5` | Medium | Replace `/app/billing` placeholder + ADR-007 v2 tax/rate/invoice/payment UI |
| **7** | **`MDM-3.7`**: MDM-3 Consolidated Acceptance Gate | **Mandatory** | `MDM-3.6` | Small-Medium | End-to-end `NP` + `US` billing/tax PG 16 + Playwright verification |
| **8** | **`TD-01`**: `StockOnHand` Handling-Unit Uniqueness | **Mandatory** | Closed `MDM-2` | Small | Dedicated migration updating `ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` with `handling_unit_id` |
| **9** | **`MDM-4.1`**: Carrier, Service, Zone & Rate Masters | **Mandatory** | Closed `MDM-2` | Medium | `CarrierMaster`, `CarrierService`, `ShippingZone`/`Rule`, `CarrierRateAgreement`, `ICarrierAdapterFactory` + Admin UI |
| **10** | **`MDM-4.2`**: Fleet, Driver, Dispatch Policy & VCTS | **Mandatory** | `MDM-4.1` | Small-Medium | `DriverProfile`, `VehicleFleet`, `DispatchPolicy`, `PublicTrackingShare`, conditional VCTS + Admin/Dispatch UI |
| **11** | **`MDM-5.1`**: Integration Hub Core, KMS Vault & DLQ | **Mandatory** | Closed `MDM-1`/`MDM-2` | Medium | `IntegrationConnection`, KMS `VaultedCredential` (`D4`), `ExternalCodeMapping`, `IntegrationOutboxEvent` + DLQ + UI |
| **12** | **`MDM-5.2`**: Approved External Connectors | **Mandatory (Partner-Gated)** | `MDM-4.1`, `MDM-5.1`, `D2`/`D5` | Medium-High | Contract-tested adapters for approved couriers, CBMS/VCTS/NRB FX, and ERP webhooks |
| **13** | **`Phase 7.5`**: Analytics & Decision Intelligence UI | **Optional Enhancement** | Closed `Phase 6.5`–`6.7` | Medium | Read-only UI dashboards for Profitability, Monitoring/Alerts & Advisory Recommendations + optional `TD-06` |
| **14** | **`MDM-6`**: Consolidated Multi-Country Audit | **Mandatory** | `MDM-3.7`, `TD-01`, `MDM-4.2`, `MDM-5.1` | Medium | Cross-country (`NP` + `US`) regression, PG16/Redis7 concurrency & 4-viewport Playwright audit |
| **15** | **`Phase 8`**: Deployment & Production Readiness | **Mandatory** | `MDM-6` | Medium-High | Production KMS provisioning, `--migrate-db` cutover & quarantine cleanup, Redis HA, OpenTelemetry alerts, go-live |

---

## 4. Deferred Technical Debt Register

| Debt ID | Origin | Description | Target Stage |
| :--- | :--- | :--- | :---: |
| **`TD-01`** | `MDM-2.7` | `ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot` enforces uniqueness without `handling_unit_id`, preventing two totes/cartons of the same item/lot from occupying the same location simultaneously. | **`TD-01` (Standalone)** |
| **`TD-02`** | `MDM-1` (`D4`) | Local DataProtection / env dev credential adapters must be replaced by production KMS / Secrets Manager backing `ObjectStorageOptions`, `CarrierWebhookOptions`, and connector secrets. | **`MDM-5.1` (adapter) / `Phase 8` (prod)** |
| **`TD-03`** | `MDM-1` (`D2`, `D5`) | Live IRD CBMS, DRI VCTS, NRB daily FX polling, and commercial Nepal courier APIs gated on official specs and partner contracts. | **`MDM-5.2`** |
| **`TD-04`** | `MDM-1.5` | Redis Sentinel/Cluster HA, OpenTelemetry/Prometheus alerts on `ConfigurationInvalidationEvent` dispatch lag/retry depth, and outbox retention cleanup. | **`Phase 8`** |
| **`TD-05`** | `MDM-1.6` | Operational steward resolution of any `PendingNormalization` / `HISTORICAL_PROVENANCE_REVIEW` quarantine records prior to production cutover. | **`Phase 8`** |
| **`TD-06`** | `MDM-0.5` | Optional `ResizeObserver`-backed overflow detection for `OutboundTableRegion` mobile horizontal-scroll hint. | **`Phase 7.5` (optional) or `MDM-6`** |

---

## 5. Closed & Next Pending Stage

- **Closed:**
  - **`MDM-3.1` — Financial & Tax Master Foundations** (`Accepted & Closed` at `946a8ab0d4a1f28a6fadae92639754a5f96066dc`, [CI Run #47073674451](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47073674451)).
  - **`MDM-3.2` — Tax Resolution & Immutable Snapshots** (`Accepted & Closed` at `5091979e9ca9d9078a80f7b84b9b6f89a92d6169`, [CI Run #47258955045](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47258955045): `.NET` `1,548/1,548`, `PG-119` including concurrent invoice approval vs tax-rule mutation, `Live Playwright` `2/2`).
- **Next Pending (requires separate authorization):** **`MDM-3.3` — Billing & Rate Card APIs**.

---

## 6. Mandatory Phase 8 Deployment Checklist (Carry-Forward Gates)

- **`TD-01` Prerequisite:** `StockOnHand` handling-unit uniqueness migration completed prior to `MDM-6` / `Phase 8`.
- **`TD-02` Production KMS / Secrets Manager:** Replace local DataProtection / dev credential adapters for `ObjectStorageOptions`, `CarrierWebhookOptions`, and connector secrets.
- **`TD-04` Cache & Outbox Operations:** Redis Sentinel/Cluster HA, OpenTelemetry/Prometheus alerts on `ConfigurationInvalidationEvent` dispatch lag/retry depth, and outbox retention cleanup.
- **`TD-05` Country & Historical Quarantine Cleanup:** Operational steward resolution of any `PendingNormalization` / `HISTORICAL_PROVENANCE_REVIEW` quarantine records prior to cutover.
- **Conditional `MDM-3.2` Legacy Migration Provenance Review (`20261203151537_Mdm32C01SnapshotProvenance`):** The `is_legacy_pre_mdm32 = TRUE` backfill for `snapshot_captured_at_utc IS NULL` assumes all unsnapshotted invoices at migration time predate `MDM-3.2`. In any environment where an intermediate `MDM-3.2` deployment generated unsnapshotted invoices prior to `C01`, operators MUST query `invoices` for `snapshot_captured_at_utc IS NULL AND created_at >= '<intermediate_mdm32_deploy_utc>'`, reset `is_legacy_pre_mdm32 = FALSE`, and complete snapshot/provenance remediation prior to approval rather than treating those records as genuine historical invoices.
