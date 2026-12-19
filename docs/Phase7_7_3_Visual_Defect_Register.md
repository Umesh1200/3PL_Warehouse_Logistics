# Phase 7.7.3 — Consolidated Visual Defect Register

- **Audited SHA:** `d46809efe006ad5ea0959c72e32d2074ae315c6d`
- **Run ID:** `full-audit-phase773` (`64` routes × `8` viewports = `512` primary combos)
- **Machine-Readable Companion:** [Phase7_7_3_Visual_Defect_Register.json](Phase7_7_3_Visual_Defect_Register.json)
- **Baseline Status:** `discovery-only-not-approved`

> Raw automated occurrences (`779`) collapse into **`20` distinct root-cause findings** (`VQA-001`–`VQA-020`). Repeated shared-component issues are consolidated once under their owning component.

---

## Summary Table (`VQA-001`–`VQA-020`)

| ID | Severity | Type | Status | Owning Component / Scope | Raw Occurrences | Target Stage | Title |
| --- | --- | --- | --- | --- | ---: | --- | --- |
| **VQA-001** | **P1** | Accessibility | confirmed-defect | `ReceivingPage` / `PutawayPage` (`OPS-01`, `OPS-02`) | `16` | **7.7.10** | `.form-select` missing accessible label (`select-name`) |
| **VQA-002** | **P2** | Visual / UX | confirmed-defect | `ProfitabilityIntelligencePage`, `TransportationAnalyticsPage`, `CarriersPage`, `FleetPage` | `4 routes` | **7.7.6 / 7.7.9 / 7.7.13** | Completely unstyled raw tab bars & duplicate unstyled `Refresh Data` button (`P764-F01` expanded) |
| **VQA-003** | **P2** | Visual / Layout | confirmed-defect | `StockOnHandPage` (`OPS-03`) | `1 route` | **7.7.10** | Colliding table headers (`AvailableAllocatedQuarantineDamagedTotal`) & unstyled raw search input |
| **VQA-004** | **P2** | Product Honesty / UX | confirmed-defect | `DashboardPage` (`CT-01`) | `1 route` | **7.7.8** | Contradictory `PROJECTIONS UNAVAILABLE` banner vs literal `0` KPIs & green `FACILITY HEALTH: 100/100` |
| **VQA-005** | **P2** | Error Handling / Security UX | confirmed-defect | `PublicTrackingPage` (`PUB-03`) | `8 viewports` | **7.7.7** | Raw RFC 9110 JSON `404` payload + `traceId` exposed to public visitors |
| **VQA-006** | **P2** | Accessibility | confirmed-defect | Shared CSS / `tokens.css` / `.brand-accent` / muted text | `252` | **7.7.5 / 7.7.15** | `color-contrast` WCAG AA failures across `61` routes |
| **VQA-007** | **P2** | Accessibility / Responsive | confirmed-defect | `Sidebar.tsx` (`a.nav-link`) & shared buttons | `238` | **7.7.6 / 7.7.7** | Undersized touch targets (`< 24×24px` or tight spacing) on mobile/tablet viewports |
| **VQA-008** | **P2** | Accessibility | confirmed-defect | Shared icon/action buttons (`aria-label`) | `128` | **7.7.6 / 7.7.15** | `label-content-name-mismatch` across `20` routes |
| **VQA-009** | **P2** | Responsive | confirmed-defect | Analytics shared filter toolbar (`AN-01`, `AN-05`) | `2+ routes` | **7.7.13 / 7.7.14** | Facility scope pill & observation window dropdown clip off right edge at `360×640` |
| **VQA-010** | **P2** | Visual / Information Hierarchy | confirmed-defect | `AppShell.tsx` + page headers (40+ routes) | `40+ routes` | **7.7.7 / 7.7.8** | Duplicate `<h1>` / card titles stacked identically across Control Tower, Analytics, Ops, Admin & MDM |
| **VQA-011** | **P2** | Visual / Data Hygiene | confirmed-defect | `DynamicEntityPage` / `MDM-11` (`Storage Locations`) | `1 route` | **7.7.9** | Raw UUID hierarchy path (`/72c0588bdf.../`) & hardcoded `"Chicago Central Hub"` subtitle under `Kathmandu Fullfillment` |
| **VQA-012** | **P2** | Navigation / IA | usability-improvement | `Sidebar.tsx` | `61 routes` | **7.7.7** | `61` non-collapsible nav items (`~16` visible at `1440×900`), wrapped labels, no search/filter |
| **VQA-013** | **P2** | Accessibility | confirmed-defect | Scrollable tables (`ADM-05`, `ADM-06`, `AN-01`, `CT-01`) | `16` | **7.7.6 / 7.7.15** | `scrollable-region-focusable` on overflow table wrappers lacking `tabIndex={0}` |
| **VQA-014** | **P2** | Accessibility | confirmed-defect | Analytics/Admin tab buttons (`ADM-06`, `AN-04`, `AN-05`) | `6` | **7.7.6 / 7.7.15** | `target-size` violation on unstyled inline tab links at `360px` viewports |
| **VQA-015** | **P3** | UI Polish / Bug | confirmed-defect | `DynamicList` empty-state button (shared MDM) | `10+ routes` | **7.7.6 / 7.7.9** | Literal double-plus `+ + New ...` label in empty-state CTAs (`MDM-05, 07, 09, 14, 15, 18, 22, 25, 27..32`) |
| **VQA-016** | **P3** | Network / Lifecycle | confirmed-defect | `Sidebar.tsx` + `schemaService.ts` | `123` | **7.7.7** | `GET /api/v1/schemas` aborted on route mount/facility resolve (bypasses cache & dedupe) |
| **VQA-017** | **P3** | Visual / Design System | design-recommendation | `tokens.css` / `base.css` / 24 inline `<style>` blocks | App-wide | **7.7.5** | Purple/indigo `#5254e6`, glow shadows, `40` uppercase rules, `505` hex color lines, `156` native `<select>` |
| **VQA-018** | **P3** | Copy / Seed Hygiene | confirmed-defect | Seed data (`FAC-ORD1`), `MDM-06`, `INT-MODAL` | `3+ routes` | **7.7.9** | Typo `"Kathmandu Fullfillment"`, `"Draft-to-VerifiedApproved"`, `"Cancel"` on read-only inspect modal |
| **VQA-019** | **P3** | Responsive / UX | usability-improvement | `OutboundOrdersPage` (`OPS-04`) | `1 route` | **7.7.11 / 7.7.14** | Filter panel consumes 70–100% viewport on tablet/mobile; misaligned filter labels on desktop |
| **VQA-020** | **P3** | Usability / Density | usability-improvement | `RolesPage` (`ADM-02`), `DashboardPage` (`CT-01`), `BillingPage` (`BIL-01`) | `3 routes` | **7.7.8 / 7.7.9 / 7.7.12** | Unpaginated raw permission dump in `ADM-02`; orphaned `4+2` KPI grid in `CT-01`; wrapped orphan tab in `BIL-01` |

---

## Detailed High-Priority Entries (`P1` & Key `P2`)

### `VQA-001` — P1 · Missing Accessible Label on `.form-select` (`select-name`)
- **Affected Routes:** `OPS-01` (`/app/inbound/receiving`), `OPS-02` (`/app/inbound/putaway`)
- **Viewports:** All 8 viewports (`16` raw occurrences)
- **Personas:** `superadmin` (and floor staff)
- **Evidence:** `full-audit-phase773/defects.json` (`ruleId: select-name`, selector `.form-select`); `contact-sheets/module-inbound---inventory.jpg`
- **Observed Behavior:** Status filter `<select className="form-select">` lacks an associated `<label>` or `aria-label`.
- **User Impact:** Screen-reader users cannot identify the purpose of the status filter control.
- **Recommended Correction:** Add `aria-label` or visible `<label htmlFor>` (and replace with shared accessible `Select` primitive in Phase 7.7.6).
- **Verification Criteria:** `@axe-core/playwright` `select-name` = `0` across all 8 viewports on `OPS-01` and `OPS-02`.

### `VQA-002` — P2 · Unstyled Tab Bars & Duplicate Refresh Controls
- **Affected Routes:** `AN-04`, `AN-05`, `ADM-06`, `ADM-07`
- **Evidence:** `screenshots/superadmin/AN-05/desktop-standard/default.png`, `screenshots/superadmin/ADM-06/desktop-standard/default.png`, `screenshots/superadmin/ADM-07/desktop-standard/default.png`, `contact-sheets/module-analytics.jpg`
- **Observed Behavior:** Tabs render as raw unspaced inline text buttons with no active state indicator; `AN-05` & `AN-04` also render a browser-default `Refresh Data` button next to `Refresh View`, and `AN-05` renders an unpadded purple `Recalculate Profitability` button.
- **Recommended Correction:** Extract a single shared `<TabBar>` component and standardize primary/secondary `<Button>` classes across all analytics and admin consoles (Phase 7.7.6).

### `VQA-003` — P2 · `OPS-03` Inventory Table Header Collision & Unstyled Input
- **Affected Routes:** `OPS-03` (`/app/inventory/stock`)
- **Evidence:** `screenshots/superadmin/OPS-03/desktop-standard/default.png`
- **Observed Behavior:** Numeric headers collide (`AvailableAllocatedQuarantineDamagedTotal`), no header/row borders, unstyled `<input>` truncates placeholder inside a wide empty white card.
- **Recommended Correction:** Migrate `OPS-03` to shared enterprise `<DataTable>` with `tabular-nums`, right-aligned numeric columns, proper cell padding, and styled search toolbar.

### `VQA-004` — P2 · `CT-01` Contradictory Telemetry Honesty
- **Affected Routes:** `CT-01` (`/app/dashboard`)
- **Evidence:** `screenshots/superadmin/CT-01/desktop-standard/default.png`
- **Observed Behavior:** Amber `PROJECTIONS UNAVAILABLE` badge coexists with literal `0` values across 6 KPI cards and green `FACILITY HEALTH: 100/100` despite `Normal (No Snapshot)`.
- **Recommended Correction:** Render `—` / `No Snapshot` / `Unavailable` instead of `0` and `Health Unavailable` instead of `100/100` when snapshot projection is unavailable (strict `PRODUCT.md` Principle #1 compliance).

### `VQA-005` — P2 · `PUB-03` Raw RFC 9110 JSON Error Exposed
- **Affected Routes:** `PUB-03` (`/track/:token`)
- **Evidence:** `screenshots/public/PUB-03/desktop-standard/default.png`
- **Observed Behavior:** Invalid tracking token displays raw backend JSON including `traceId` directly in a red alert box.
- **Recommended Correction:** Intercept 404/error responses in `PublicTrackingPage` and render a clean, branded `"Shipment not found or link expired"` state with a retry input and link back to `/`.
