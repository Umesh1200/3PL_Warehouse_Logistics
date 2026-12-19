# Phase 7.7.0 — Frontend Route & Component Inventory

- **Frontend Root:** `src/UI/Nexus3PLFrontend` (`51` page `.tsx` files, `60` component `.tsx` files, `6` CSS stylesheets, `26` Vitest files, `14` live Playwright specs, `2` Playwright configs).
- **Routing:** Client-side `RouterContext` in `src/App.tsx` + `ADMIN_SCHEMA_ROUTES` (`src/config/adminRoutes.ts`).

---

## 1. Reconciled Route Inventory (`64` unique reachable routes)

Previously reported "64 routes" reconciled cleanly:
- **3** public/auth routes (note: `/track/*` is a dynamic token route, not a separate static screen).
- **29** unique authenticated static/dedicated routes (aliases `/app` → `/app/dashboard`, `/app/inbound` → `/app/inbound/receiving`, `/app/inventory` → `/app/inventory/stock`, `/app/outbound` → `/app/outbound/orders`, `/app/transportation` → `/app/transportation/dispatch` do **not** inflate the unique count).
- **32** unique dynamic `ADMIN_SCHEMA_ROUTES` beyond `/app/admin/facilities` and `/app/admin/clients` (which have dedicated pages in `App.tsx`, totaling `34` entries in `adminRoutes.ts`).
- **Wildcard fallback:** unmatched paths render `LandingPage` (not counted as a business route).

| Domain | Unique Routes | Key Sub-Tabs / Workbenches | Role Scope | Modernization Wave |
| --- | --- | --- | --- | --- |
| Public & Auth | `3` (`/`, `/login`, `/track/:token`) | Public tracking lookup; dev-only email shortcuts (`import.meta.env.DEV`) | Public | Wave 1 (Shell/Auth) |
| Control Tower | `1` (`/app/dashboard`) | Header, shift clock, KPI grid, bottlenecks, telemetry, launchpad, queues | Staff, Client (redacted) | Wave 2 (Dashboard) |
| Analytics (Phase 7.5) | `7` (`/app/analytics/{inventory,slotting,workforce,transportation,profitability,monitoring,decisions}`) | 4 tabs each on Inventory, Slotting, Workforce, Transportation, Profitability, Monitoring; cross-domain synthesis on Decisions | Staff; Client on Inventory, Transportation (non-financial), Monitoring, Decisions | Wave 4 (Analytics & `P764-F01` fix) |
| Dedicated Admin | `11` (`/app/admin/{users,roles,clients,facilities,normalization-quarantine,carriers,fleet,integrations,tax-jurisdictions,tax-rate-rules,client-tax-profiles}`) | Integration Hub (5 tabs: Connections, Vault, Code Mappings, Outbox/DLQ, Connectors); modals for CRUD/replay/rotation | Staff (`clients`, `facilities`, `client-tax-profiles` allow Client) | Wave 3 (Admin & MDM) |
| Dynamic MDM & Policies (`ADMIN_SCHEMA_ROUTES`) | `32` unique (`9` Global, `6` Warehouse, `5` Client/Partner, `4` Item/Catalog, `8` Ops Policies) | Rendered by `MetadataAdminPage` → `DynamicEntityPage` → `DynamicList` / `DynamicForm` / `EffectivePolicyInspector` | Per-entity `requiredPermissions` & `allowedUserTypes` | Wave 3 (Dynamic Engine) |
| Inbound & Inventory | `3` (`/app/inbound/receiving`, `/app/inbound/putaway`, `/app/inventory/stock`) | ASN scanning, discrepancy approval, dual-scan putaway, stock ledger | Staff, Client (read-scoped) | Wave 5 (Ops Workbenches) |
| Outbound & Dispatch | `6` (`/app/outbound/{orders,waves,picking,packing,shipping}`, `/app/transportation/dispatch`) | 16 modal/drawer workflows (`OrderCreateModal`, `OrderDetailDrawer`, `PickWaveGenerateModal`, `ShortPickModal`, `CartonizationPanel`, `BillOfLadingModal`, `DriverAssignModal`, `ProofOfDeliveryModal`, etc.) | Staff (`orders`, `dispatch` scoped for Client/Driver) | Wave 5 (Ops Workbenches) |
| Billing & Statutory | `1` (`/app/billing`) | 6 tabs (`Invoices/Credit Notes/Disputes`, `Rate Cards`, `Billing Periods`, `Payments/AR`, `CBMS Queue`, `Tax Masters`) | Staff, Client (scoped) | Wave 5 (Billing) |

*(Total unique business routes: `3 + 1 + 7 + 11 + 32 + 3 + 6 + 1 = 64`.)*

---

## 2. Reusable Component Inventory & Architecture Map

| Category | Existing Implementations (`src/components/`) | Key Issues / Gaps | Reuse / Migration Strategy | Priority |
| --- | --- | --- | --- | --- |
| **Foundation** | `styles/tokens.css`, `base.css`, `common/AppIcon.tsx` (`lucide-react`) | Purple `#5254e6`, 24 inline `<style>` blocks, no density tokens, no local fonts | Refactor tokens first (CSS variables); eliminate inline `<style>` incrementally | **P0** |
| **Navigation & Shell** | `layout/{AppShell,Header,Sidebar}.tsx`, `auth/{ProtectedRoute,PermissionGuard}.tsx` | Fixed `260px` sidebar, ~60+ flat items when expanded, wrapping labels, no collapsible groups or nav search | **Upgrade** in place: collapsible sections, compact rail option, filter input, unified scroll ownership | **P0** |
| **Forms & Modals** | `dynamic/DynamicForm.tsx`, `common/Modal.tsx`, `outbound/*Modal.tsx` (`12`+ modals) | 156 native `<select>`s, inconsistent heights/focus, no shared `Select`/`Combobox`/`DateRange`/`Drawer` | **Keep `Modal.tsx` focus lifecycle** (C01 fix); introduce cohesive input/select/combobox/drawer primitives | **P1** |
| **Data Grids / Lists** | `dynamic/DynamicList.tsx`, `outbound/OutboundTableRegion.tsx`, ad-hoc `<table>`s | Inconsistent sorting/filtering/padding, no column visibility/pinning/density toggle, ad-hoc empty/loading states | **Standardize** on a reusable `<DataTable>` wrapper (TanStack Table recommended in Doc 3) | **P1** |
| **Feedback & Status** | `common/StatusBadge.tsx`, `outbound/OutboundStatusBadge.tsx`, `analytics/FreshnessBadge.tsx`, `analytics/AnalyticsStatesAndNotices.tsx` | Multiple parallel badge implementations, forced uppercase, missing toast/skeleton/confirm-dialog standards | **Consolidate** into unified `<StatusBadge>` (sentence/title case option), `<InlineAlert>`, `<Skeleton>`, `<ConfirmDialog>` | **P1** |
| **Analytics & Charts** | `analytics/` (`13` components incl. 6 custom SVG charts: `AffinityClusterSvg`, `GeometricPackingSvg`, `ParetoCurveSvg`, `PercentileRangeChartSvg`, `SpatialGridHeatmapSvg`, `WorkforceTimeBreakdownSvg`, `WorkforceTrendSvg`) | Custom SVGs lack unified tooltips/resize/export; `ProfitabilityIntelligencePage` CSS mismatch (`P764-F01`) | **Preserve domain-specific SVGs** where working cleanly (`GeometricPackingSvg`, `SpatialGridHeatmapSvg`); standardize wrapper chrome + fix `P764-F01` first | **P2** |
| **Billing** | `billing/` (`7` panel components) | Shares `billing.css` (`6 KB`); relies on ad-hoc tables & native `<select>` | Align with shared tokens, `<DataTable>`, and unified `<Tabs>` | **P2** |
| **Marketing / Public** | `LandingPage.tsx`, `HeroSection.tsx`, `Navbar.tsx`, `Footer.tsx`, `CapabilitiesGrid.tsx`, `TrackingSimulator.tsx` | Visual identity tied to `#5254e6` | Refresh palette & typography last, preserving public route behavior | **P3** |

---

## 3. Existing Stylesheet & Inline Style Hotspots

- `src/styles/outbound.css` (`23,858 B`) — largest single stylesheet; mixes layout, badges, modals, and responsive tweaks.
- `src/styles/analytics.css` (`11,616 B`) & `src/styles/dashboard.css` (`11,082 B`) — inconsistent tab/button class names vs. `base.css`.
- `src/styles/billing.css` (`6,011 B`), `src/styles/base.css` (`3,303 B`), `src/styles/tokens.css` (`2,574 B`).
- **24 inline `<style>` blocks** (`AppShell`, `Header`, `Sidebar`, `Modal`, `StatusBadge`, `DynamicEntityPage`, `DynamicForm`, `DynamicList`, `EffectivePolicyInspector`, `UsersPage`, `RolesPage`, `NormalizationQuarantinePage`, `ReceivingPage`, `PutawayPage`, `StockOnHandPage`, `LoginPage`, `LandingPage`, `HeroSection`, `Navbar`, `Footer`, `CapabilitiesGrid`, `TrackingSimulator`, `PermissionGuard`, `ProtectedRoute`).
