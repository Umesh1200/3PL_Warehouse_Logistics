# Phase 7.7.3 — Navigation & Information Architecture Audit

- **Source Inspected:** `src/UI/Nexus3PLFrontend/src/components/layout/Sidebar.tsx` (`606` lines) + `e2e-visual/manifests/routes.ts` (`64` routes)
- **Constraint:** Proposed hierarchy preserves **100% of existing 64 routes**, permissions, and tenant/facility boundaries. **Do not implement yet** (scheduled for Phase 7.7.7 after Phase 7.7.4 prototype approval).

---

## 1. Current State Problems (`VQA-012`)

| Metric | Current Measured Value | Impact |
| --- | --- | --- |
| **Simultaneously visible SuperAdmin items** | **`61` items** | Extreme vertical overload inside a fixed `260px` sidebar |
| **Items visible above fold (`1440×900`)** | **`~16` (`26%`)** | Billing, Admin, RBAC, Integrations, and all 32 MDM pages require deep scrolling |
| **Non-collapsible sections** | **`7` flat sections** | `GLOBAL & PLATFORM` alone dumps `18` unrelated items together |
| **Wrapped labels** | **`2+` lines** | `Transportation & Carrier Analytics`, `Profitability & Cost-to-Serve` |
| **Search / Filter / Collapse / Recents** | **None** | Slow daily switching for ops managers and platform admins |

---

## 2. Proposed Enterprise Navigation Hierarchy (All 64 Routes Mapped)

All sections **collapsible** (remembering state in `localStorage`), paired with a **quick-filter input** (and optional future `Ctrl+K` command palette).

| Proposed Group | Routes Mapped (Exact Existing Paths) | Default State |
| --- | --- | --- |
| **Public (Unauthenticated)** | `/`, `/login`, `/track/:token` (`PUB-01..03`) | Outside shell |
| **Overview** | `/app/dashboard` (`CT-01` Control Tower) | Always visible |
| **Warehouse Operations** | `/app/inbound/receiving` (`OPS-01`), `/app/inbound/putaway` (`OPS-02`) | Expanded |
| **Inventory** | `/app/inventory/stock` (`OPS-03`) | Expanded |
| **Outbound** | `/app/outbound/orders` (`OPS-04`), `/app/outbound/waves` (`OPS-05`), `/app/outbound/picking` (`OPS-06`), `/app/outbound/packing` (`OPS-07`), `/app/outbound/shipping` (`OPS-08`) | Expanded |
| **Transportation** | `/app/transportation/dispatch` (`OPS-09`), `/app/admin/carriers` (`ADM-06`), `/app/admin/fleet` (`ADM-07`) | Collapsed (or Expanded for dispatchers) |
| **Commercial & Finance** | `/app/billing` (`BIL-01`), `/app/admin/tax-jurisdictions` (`ADM-09`), `/app/admin/tax-rate-rules` (`ADM-10`), `/app/admin/client-tax-profiles` (`ADM-11`) | Collapsed |
| **Analytics & Intelligence** | `/app/analytics/inventory` (`AN-01`), `/app/analytics/slotting` (`AN-02`), `/app/analytics/workforce` (`AN-03`), `/app/analytics/transportation` (`AN-04`), `/app/analytics/profitability` (`AN-05`), `/app/analytics/monitoring` (`AN-06`), `/app/analytics/decisions` (`AN-07`) | Collapsed / Toggle |
| **Master Data** *(sub-grouped)* | **Global Reference:** `countries` (`MDM-01`), `currencies` (`MDM-02`), `timezones` (`MDM-03`), `uom` (`MDM-04`), `legal-entities` (`MDM-05`), `compliance-policies` (`MDM-06`), `fx-rates` (`MDM-07`), `holiday-calendars` (`MDM-08`), `facility-calendars` (`MDM-09`)<br>**Warehouse:** `facilities` (`ADM-04`), `zones` (`MDM-10`), `locations` (`MDM-11`), `location-hierarchy-rules` (`MDM-12`), `dock-doors` (`MDM-13`), `equipment` (`MDM-14`), `packaging-materials` (`MDM-15`)<br>**Clients & Partners:** `clients` (`ADM-03`), `client-contacts` (`MDM-16`), `client-facility-access` (`MDM-17`), `client-preferences` (`MDM-18`), `customers` (`MDM-19`), `suppliers` (`MDM-20`)<br>**Items & Catalog:** `items` (`MDM-21`), `item-categories` (`MDM-22`), `item-barcodes` (`MDM-23`), `packaging-units` (`MDM-24`)<br>**Operational Policies:** `policies/allocation`, `putaway`, `picking`, `slotting`, `affinity`, `wave`, `replenishment`, `cycle-count` (`MDM-25..32`) | Collapsed |
| **Administration** | `/app/admin/users` (`ADM-01`), `/app/admin/roles` (`ADM-02`), `/app/admin/normalization-quarantine` (`ADM-05`) | Collapsed |
| **Integrations** | `/app/admin/integrations` (`ADM-08`) | Collapsed |
| **User Settings** *(future / profile menu)* | Sign Out + future profile/density preferences (move out of sidebar footer) | Header profile menu |

**Label Shortening Recommendations (prevent 2-line wrap):**
- `Transportation & Carrier Analytics` → `Carrier Analytics`
- `Profitability & Cost-to-Serve` → `Profitability`
- `Space, Slotting & Affinity` → `Space & Slotting`
- `Workforce Intelligence` → `Workforce`
- `Packing & Cartonization` → `Packing`
- `Shipment Consolidation` → `Shipping & BOL`

---

## 3. Deferred New Navigation Capabilities

Evaluate post-redesign as separate scoped enhancements (no backend change required):
- Sidebar collapse-to-icon-rail mode (`260px` ↔ `64px`).
- `Ctrl+K` quick-jump command palette.
- Pinned favorites & recent pages in `localStorage`.
