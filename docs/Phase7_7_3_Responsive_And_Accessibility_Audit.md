# Phase 7.7.3 — Responsive & Accessibility Audit

- **Run ID:** `full-audit-phase773` (`Chromium 159.0.8154.59`, `win32 10.0.26300`)
- **Viewport Matrix:** `8` profiles (`1920×1080`, `1440×900`, `1366×768`, `1024×768`, `768×1024`, `390×844`, `360×800`, `360×640`)
- **WCAG 2.2 AA Scanning:** `@axe-core/playwright` (`VISUAL_QA_A11Y_MODE=full`) — **`512 / 520` (`98.5%`)** scanned (`418` violations, `96` incomplete).

---

## 1. Automated Accessibility Findings Breakdown (`418` Violations)

| Severity | Axe Rule ID | Occurrences | Affected Routes | Root Cause & Remediation Target |
| --- | --- | ---: | ---: | --- |
| **P1** | `select-name` | **`16`** | `2` (`OPS-01`, `OPS-02`, all 8 viewports) | `.form-select` status dropdown lacks `<label>` / `aria-label`. **Fix in 7.7.10** (or quick win). |
| **P2** | `color-contrast` | **`252`** | **`61`** (all 8 viewports) | `.brand-accent`, muted text, and badge combinations fail WCAG AA `4.5:1`. **Fix centrally in 7.7.5** tokens. |
| **P2** | `label-content-name-mismatch` | **`128`** | **`20`** (all 8 viewports) | Buttons with `aria-label` (e.g., `Open Enterprise Portal`) override/mismatch visible button text. **Fix in 7.7.6**. |
| **P2** | `scrollable-region-focusable` | **`16`** | `4` (`ADM-05`, `ADM-06`, `AN-01`, `CT-01`) | Overflowing `.billing-table-wrap` / table containers lack `tabIndex={0}` for keyboard scrolling. **Fix in 7.7.6 / 7.7.15**. |
| **P2** | `target-size` | **`6`** | `3` (`ADM-06`, `AN-04`, `AN-05` at `360px`) | Unstyled inline tab buttons (`prof-tab-clients`, etc.) fail WCAG 2.5.8 `24×24px` minimum. **Fix in 7.7.6** with shared `<TabBar>`. |

*(In addition, `238` layout/control touch-target findings were recorded across `25` routes on `tablet-landscape`, `tablet-portrait`, `mobile-standard`, `mobile-small`, and `warehouse-handheld`, primarily `a.nav-link` spacing/sizing inside `Sidebar.tsx`.)*

---

## 2. Viewport-by-Viewport Usability Findings

| Viewport | Status | Key Visual & Usability Observations |
| --- | --- | --- |
| **1920×1080 (Full HD)** | Functional | Excessive whitespace around `1200px` max-width containers and sparse cards. |
| **1440×900 (Standard Desktop)** | Functional | Baseline reference. Sidebar exposes only `~16 / 61` items above fold; `CT-01` pushes Bottleneck Diagnostics down; `OPS-03` headers collide. |
| **1366×768 (Laptop)** | Constrained | Tight vertical height exaggerates duplicate `<h1>` headers and oversized `CT-01` hero banner; horizontal scroll pressure on wide analytics filters. |
| **1024×768 (Tablet Landscape)** | Functional / Dense | Sidebar still consumes `260px` leaving only `764px` content width; tables need sticky horizontal scroll cues. |
| **768×1024 (Tablet Portrait)** | Mixed | Mobile drawer toggle works cleanly; `OPS-04` expanded filter panel consumes `~70%` of screen height; good horizontal scroll hint inside `OPS-04` table. |
| **390×844 (Mobile Standard)** | Degraded | Header facility select truncates to `FAC-O...`; `CT-01` dark hero fills `100%` above the fold; `OPS-04` filter panel fills `100%` above the fold. |
| **360×800 (Small Mobile)** | Degraded | Same traps as `390×844` plus tighter button wrapping on `ADM-06`/`AN-04`/`AN-05`. |
| **360×640 (Warehouse Handheld)** | **Poor** | **`AN-01` & `AN-05` clip facility pill & observation window dropdown off the right edge**; `CT-01` hero leaves zero KPI visibility above the fold; unstyled tab buttons fail `target-size`. |

---

## 3. Keyboard Navigation & Screen Reader Checklist

- **Global `:focus-visible` (`base.css:40`):** Covers `button`, `input`, `select` only — must extend to `textarea`, `a`, `[role="tab"]`, and `[tabindex]`.
- **Escape Key:** Verified implemented for `Sidebar` mobile drawer (`Sidebar.tsx:78-85`) and `Modal.tsx`.
- **Landmark Structure:** `<header>`, `<main>`, and `<nav>` present; eliminate duplicate `<h1>` elements across 40+ routes so each page has **exactly one `<h1>`**.
- **Top 5 Accessibility Quick Wins:**
  1. Add `aria-label` to `.form-select` in `OPS-01` & `OPS-02` (clears **100% of P1 findings**).
  2. Tighten `tokens.css` muted/accent colors to guarantee `≥ 4.5:1` contrast (clears majority of **`252` P2 findings**).
  3. Align `aria-label` text with visible text on icon/portal buttons (clears **`128` P2 findings**).
  4. Add `tabIndex={0}` + `role="region"` + `aria-label` on horizontal table scroll wrappers (clears **`16` P2 findings**).
  5. Replace unstyled inline tab links on `ADM-06`, `ADM-07`, `AN-04`, `AN-05` with padded `<TabBar>` buttons (`min-height: 36px` desktop / `44px` touch).
