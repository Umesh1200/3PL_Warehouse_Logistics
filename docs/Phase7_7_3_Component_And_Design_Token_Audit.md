# Phase 7.7.3 — Component & Design Token Audit

- **Audited Source:** `src/UI/Nexus3PLFrontend/src/` (`d46809e`)
- **Total Global Stylesheets:** `6` files (`58,444` bytes)
  - `outbound.css` (`23,858 B`), `analytics.css` (`11,616 B`), `dashboard.css` (`11,082 B`), `billing.css` (`6,011 B`), `base.css` (`3,303 B`), `tokens.css` (`2,574 B`)
- **Inline `<style>` Blocks Inside `.tsx`:** **`24` files** (bypass centralized tokens & cause inconsistent hover/focus/spacing/radius rules)

---

## 1. Quantitative Static & Layout Metrics

| Metric | Measured Value | Impact / Modernization Need |
| --- | ---: | --- |
| **Native `<select>` elements (production `.tsx`)** | **`156`** | Zero searchability, poor OS chrome consistency, long-option truncation, inconsistent mobile pickers. Replace selectively with Radix UI `Select` / combobox **after** Phase 7.7.4. |
| **`text-transform: uppercase` rules** | **`40`** | Forced uppercase across `.badge`, breadcrumbs, headers, KPI labels, and buttons hurts scanability. |
| **Purple / indigo hex color lines** | **`27`** | Hardcoded `#5254e6`, `#4345d0`, `#4f46e5`, `#6366f1`, etc., scattered outside `tokens.css`. |
| **All hardcoded hex color lines** | **`505`** | Major theming drift; prevents clean theme/density tuning and caused `252` `color-contrast` findings. |
| **`box-shadow:` declarations** | **`47`** | Over-elevated cards and purple button glow (`--shadow-glow`) add clutter. |
| **`linear-gradient` / `radial-gradient` lines** | **`5`** | Dark hero (`dashboard.css:13`) and landing washes (`PUB-01`). |
| **`tabular-nums` references** | **`7`** | Severely underused; financial amounts, inventory counts, weights, and timestamps fail to align vertically. |

---

## 2. Token & Component Discrepancies Observed

| Element / Token | Current Implementation | Defect / Inconsistency | Target Token / Spec (Phase 7.7.5) |
| --- | --- | --- | --- |
| **Brand Primary** | `#5254e6` (`tokens.css:4`) + glow | Generic Sneat purple | `#155EEF` operational blue (candidate; validate in `7.7.4`) |
| **Font Stack** | `'Inter'` via Google Fonts CDN (`index.html`) | Offline warehouse failure risk; missing Devanagari fallback | Locally bundled WOFF2 (`Inter` or `IBM Plex Sans`) + `Noto Sans Devanagari` |
| **Heading Weights** | Fractional `650`, `750` (`AppShell.tsx:65`, `dashboard.css:65`) | Browser-synthesized inconsistent weight rendering | Standard `400`, `500`, `600`, `700` |
| **Button `.btn`** | `min-height: 44px; min-width: 44px` globally (`base.css:52`) | Oversized desktop toolbars (`ADM-06`, `OPS-04`), unstyled buttons on `AN-05` | Dual density: `32px–34px` compact desktop / `40px–44px` touch/mobile |
| **Focus Ring** | `button, input, select:focus-visible` (`base.css:40`) | Missing `textarea`, `a`, `[role="tab"]`, `[tabindex]` | Global `:focus-visible` covering all interactive elements |
| **Card Surface** | `padding: 24px; border-radius: 10px; box-shadow: var(--shadow-card)` | Wasteful padding and drop shadows on every container | Flat `#FFFFFF`, `1px solid #E4E7EC`, `12px–16px` compact padding, `6px–8px` radius |
| **Tab Strips** | 3 conflicting styles: purple pill (`AN-01/02/03/06/07`, `ADM-08`), wrapped pill (`BIL-01`), **completely unstyled plain text** (`AN-04/05`, `ADM-06/07`) | Severe visual inconsistency & missing active indicator | Single accessible `<TabBar>` underline/segmented component |
| **Empty-State CTA** | `DynamicList` concatenates `+` icon with `+ New ...` label | Renders literal **`+ + New ...`** across 14+ MDM routes | Remove duplicate `+` prefix in `DynamicList` |
| **Hardcoded AppShell Bg** | `AppShell.tsx:34` (`background: #f5f5f9`) | Bypasses `var(--bg-app)` | Reference `var(--bg-app)` |

---

## 3. Keep / Enhance / Replace Inventory

- **Keep & Evolve:** `AppIcon.tsx` (`lucide-react`), `DynamicList.tsx` (fix `+ +`, badge restraint, UUID hierarchy formatting), `Modal.tsx` (preserve `C01` focus lifecycle; rename `Cancel`→`Close` on read-only views), custom SVG chart components.
- **Enhance Centrally:** `AppShell.tsx` (eliminate duplicate `<h1>`), `Header.tsx` (compact facility switcher without uppercase prefix), `Sidebar.tsx` (collapsible groups + search), `DynamicForm.tsx` (consistent validation & `Save`/`Cancel` footer).
- **Replace (after Phase 7.7.4 approval):** Native `<select>` in high-volume filters/forms (with Radix UI `Select`/combobox), ad-hoc table markup (`OPS-03`, `ADM-02`) with TanStack Table-backed `<DataTable>`, raw error box in `PUB-03` with branded `<ErrorState>`, and unstyled inline tab strips with `<TabBar>`.

---

## 4. Inline `<style>` Block Debt (24 Files)

`PermissionGuard.tsx`, `ProtectedRoute.tsx`, `Modal.tsx`, `StatusBadge.tsx`, `DynamicEntityPage.tsx`, `DynamicForm.tsx`, `DynamicList.tsx`, `EffectivePolicyInspector.tsx`, `AppShell.tsx`, `Header.tsx`, `Sidebar.tsx`, `CapabilitiesGrid.tsx`, `Footer.tsx`, `HeroSection.tsx`, `Navbar.tsx`, `TrackingSimulator.tsx`, `NormalizationQuarantinePage.tsx`, `RolesPage.tsx`, `UsersPage.tsx`, `LoginPage.tsx`, `PutawayPage.tsx`, `ReceivingPage.tsx`, `StockOnHandPage.tsx`, `LandingPage.tsx`.
