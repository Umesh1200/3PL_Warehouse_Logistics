# Nexus3PL — Enterprise Design System (`DESIGN.md`)

- **Canonical Direction:** **Nexus3PL Design System v2** (Stitch Project `2758940102867754370`, Asset `assets/285918517000143013`) — evolved from Concept D
- **Status:** **Phase 2 Foundation Implemented (Tailwind CSS v4 + shadcn/ui + Radix UI + Recharts + Sonner)**
- **Reference Implementation:** `src/UI/Nexus3PLFrontend/src/design-system/`, `src/UI/Nexus3PLFrontend/src/lib/cn.ts`, & `src/UI/Nexus3PLFrontend/src/components/ui/`
- **Golden Visual Baselines:** [`docs/visual-evidence/golden-baselines/manifest.json`](docs/visual-evidence/golden-baselines/manifest.json) (`25` SHA-256-verified PNGs)

---

## 1. Visual Identity & Design Principles

Nexus3PL is a high-precision commercial enterprise platform for multi-tenant, multi-country 3PL warehouse management, transportation, and financial intelligence.

- **Palette & Restraint (Approved v2 Brand Sheet):**
  - Deep Navy sidebar & dark hero scrims (`--ds-nav-bg` / `--ds-brand-navy`, `#0B1B3D`).
  - Royal Blue primary accent (`--ds-brand-primary`, `#2563EB`; hover `#1D4ED8`).
  - Cyan secondary accent (`--ds-brand-accent`, `#0284C7`; soft `#F0F9FF`).
  - Neutral application canvas (`--ds-bg-canvas`, `#F8FAFC`) and crisp white content surfaces (`--ds-bg-surface`, `#FFFFFF`) separated by subtle borders (`--ds-border-subtle`).
  - **Logo Mark:** Interlocking isometric hexagonal **"N"** ribbon (`logo-mark.svg` light / `logo-mark-dark.svg` dark) rendered via `<BrandLogo />`.
  - **Avoid:** purple/indigo legacy gradients, decorative glows, unnecessary nested cards, forced all-uppercase headings, and redundant status badge clutter.
- **Hierarchy & Copy:** Sentence-case headings, single `<h1>` per route, concise operational labels (no repeated facility pills or duplicate refresh buttons), and explicit Bikram Sambat (`BS`) dual dates alongside Gregorian dates for Nepal (`NP` / `Asia/Kathmandu`) scopes.

---

## 2. Authoritative Token Architecture

Single source of truth inside `src/UI/Nexus3PLFrontend/src/design-system/` (loaded deterministically via `index.css` and bridged to legacy variables in `src/styles/tokens.css`):

| File | Responsibility |
| --- | --- |
| `fonts.css` | Local `@font-face` declarations for variable OFL **Inter** (`100–900`) and **Noto Sans Devanagari** (`100–900`) served from `/fonts/`. Zero external CDN dependencies. |
| `primitives.css` | Raw scales (`--ds-primitive-*`): 8 palettes, `4px` spacing scale, radii, type scale, weights, line heights (incl. Devanagari `1.65`), letter spacing, and motion timings. |
| `semantic.css` | Semantic & component token contracts: `--ds-bg-*`, `--ds-nav-*`, `--ds-text-*`, `--ds-border-*`, `--ds-brand-*`, `--ds-status-*` (`success`, `warning`, `danger`, `info`, `neutral`), `--ds-evidence-*` (`missing`, `stale`, `restricted`, `zero`), `--ds-font-*`, `--ds-chart-*`, and `--ds-btn-*` / `--ds-input-*` / `--ds-table-*` / `--ds-dialog-*` / `--ds-drawer-*`. |
| `accessibility.css` | Opt-in WCAG 2.2 AA utilities (`.ds-sr-only`, `.ds-tabular`, `.ds-mono`, `.ds-devanagari`, `.ds-focus-ring`, `.ds-status-marker`), `prefers-reduced-motion: reduce`, and `forced-colors: active`. |
| `tailwind.css` | Zero-conflict Tailwind CSS v4 entry (`@theme` + `utilities.css` WITHOUT Preflight so legacy pages stay intact during Phase 3 migration). |
| `tokens.ts` | Typed contract mirroring `DensityMode`, `BREAKPOINTS`, `SHELL_DIMENSIONS`, `EvidenceState`, `DENSITY_STORAGE_KEY`, and `applyDensityAttribute()`. |

---

## 3. Typography & Numerals

- **Primary Font:** Locally hosted variable **Inter** (`--ds-font-sans`).
- **Multilingual Fallback:** Locally hosted variable **Noto Sans Devanagari** (`--ds-font-devanagari`) supporting Nepali warehouse and address data offline.
- **Tabular Numerals:** Apply `font-variant-numeric: tabular-nums` (`.ds-tabular`) on KPI figures, quantities, currency amounts, timestamps, and sortable table columns.

---

## 4. Application Shell, Breakpoints & Density Contracts

- **Shell Dimensions (`SHELL_DIMENSIONS` + `shell.css`):**
  - Expanded sidebar: `240px` desktop (`> 1080px`), `212px` tablet-landscape (`769–1080px`).
  - Collapsed navigation rail: `64px` with accessible tooltips.
  - Sticky topbar: `52px` desktop, `56px` mobile (`<= 768px`) with `44×44px` minimum touch targets and `env(safe-area-inset-bottom)` safe-area padding.
  - Command palette: `Ctrl+K` / `Cmd+K` global shortcut — explicitly **never hijacks** `[data-barcode-input]` scanner fields.
- **Density Modes (`[data-ds-density]`):**
  - `compact` (default desktop): `34px` controls, `36px` single-line table rows.
  - `comfortable`: `40px` controls, `44px` table rows.
  - `touch` (tablet/mobile/handheld): `44px` controls, `52px` table rows.
- **RF Handheld Ergonomics (`<= 640px`):** `16px` input font-size (prevents iOS/Android focus-zoom), `48px` full-width primary floor action buttons, `touch-action: manipulation`, and modal widths capped to `calc(100vw - 16px)` / `calc(100dvh - 24px)`.
- **Breakpoints (`BREAKPOINTS`):** `1920`, `1440`, `1366`, `1024`, `768`, `390`, `360` (`× 640` handheld height).

---

## 5. Shared Enterprise Component Library (`src/components/ui/`)

Import from `src/components/ui/index.ts` (never duplicate token definitions or bypass Radix primitives for overlays):

- **`Button.tsx`:** `Button`, `IconButton`, `ButtonGroup` with loading, disabled, destructive, and density-aware sizing.
- **`Inputs.tsx`:** `TextInput`, `Textarea`, `SearchInput`, `PasswordInput`, `FormField` (ARIA wiring & `aria-describedby` merging), and exact BigInt-scaled `NumberInput` (`validateNumberInput` rejects precision-changing floats and unsafe integers before `Number` conversion).
- **`Display.tsx`:** `Badge`, `StatusBadge`, `Avatar`, `Divider`, `Spinner`, `Skeleton`, `Alert`, `EmptyState`, `ErrorState`, `LoadingState`, `Pagination`, `Breadcrumb`, `Card`, `Section`, `PageHeader`.
- **`Overlays.tsx`:** Built on `@radix-ui/react-dialog`, `react-alert-dialog`, `react-popover`, `react-dropdown-menu`, `react-tooltip`, and `react-tabs` — full focus containment, Tab/Shift+Tab wrapping, topmost-layer Escape dismissal, scroll locking, and trigger focus restoration.
- **`Selectors.tsx`:** `Select`, `Combobox`, `MultiSelect`, race-fenced `AsyncCombobox` (immediate abort/generation advance on input intent, scope isolation, retry preserving failed query), and arbitrary-depth `HierarchicalLocationSelect` with collision-aware popup placement.
- **`Warehouse.tsx`:** Scanner-friendly barcode inputs, UOM-partitioned receiving summaries, redacted KPI cards, and accessible scrollable `DataTable` regions.

---

## 6. Data Honesty & Evidence States

Every metric and operational panel must represent its true evidence state using `--ds-evidence-*` tokens:

- **`live`:** Verified current backend observation.
- **`missing`:** Unavailable projection — display **`—`** and `Projections Unavailable` (never fabricate `0` or `100/100`).
- **`stale`:** Outdated snapshot — clearly distinguish last successful sync from latest refresh attempt.
- **`restricted`:** RBAC-redacted field or `HTTP 403` page — never leak unauthorized values in DOM or alternate views.
- **`zero`:** Verified zero activity — distinct from loading placeholders and missing projections.
- **UOM Integrity:** Never combine heterogeneous units (`EA + CS`) without an authoritative item-specific conversion factor.
- **Public Errors:** Never render raw RFC 9110 ProblemDetails JSON to users; map `404`/`410`/error payloads to clear actionable messages.

---

## 7. Accessibility (WCAG 2.2 AA) & Performance Guardrails

- **Accessibility:**
  - `.n3-skip-link` (`Skip to main content`) targeting `<main id="main-content" tabIndex={-1}>` on authenticated shell and public landing pages (WCAG 2.4.1).
  - Dynamic route-aware `document.title` (`${pageTitle} — Nexus3PL`, WCAG 2.4.2).
  - Single `<h1>` per route, labeled `<nav aria-label="Primary navigation">`, and `tabIndex={0} role="region" aria-label="..."` on every horizontally scrollable table wrapper.
  - WCAG 2.5.3 `label-content-name-mismatch` compliance (any `aria-label` must start with visible label text).
  - Global `:focus-visible` outlines (`#155eef`), `prefers-reduced-motion: reduce`, and `forced-colors: active`.
- **Performance:**
  - Route-level `React.lazy` + `<React.Suspense>` splitting in `src/App.tsx` (28 secondary routes lazy-loaded; `LandingPage`, `LoginPage`, and `DashboardPage` eager).
  - Self-contained CSS imports per lazy route chunk.
  - Windows-safe `manualChunks` in `vite.config.ts` (`vendor-react`, `vendor-radix`, `vendor-lucide`) — zero `> 500 kB` chunk warnings (`index-*.js` ~`197.6 kB` / `52.7 kB` gzip).
  - `server.watch.ignored` excludes `visual-qa-results/**`, `playwright-report/**`, and `test-results/**`.

---

## 8. Visual QA & Golden Baseline Governance

- **Infrastructure:** `src/UI/Nexus3PLFrontend/e2e-visual/` + `playwright.visual.config.ts` + `scripts/qa/run-visual-batches.ps1`.
- **Verification Commands (from `src/UI/Nexus3PLFrontend/`):**
  - `npm run qa:visual:selftest` — detector, readiness, privacy, coverage, and scroll-clipping self-tests (`15/15`).
  - `npm run qa:visual:dryrun` — route manifest drift check against `App.tsx` and `ADMIN_SCHEMA_ROUTES` (`64/64` routes, `512/512` combinations).
  - `npm run build` — TypeScript check + production Vite bundle (`0` errors, `0` chunk warnings).
- **Golden Baselines:** Registered in [`docs/visual-evidence/golden-baselines/manifest.json`](docs/visual-evidence/golden-baselines/manifest.json) (`25` PNGs with full SHA-256 digests). Never overwrite approved golden baselines without explicit change review.
