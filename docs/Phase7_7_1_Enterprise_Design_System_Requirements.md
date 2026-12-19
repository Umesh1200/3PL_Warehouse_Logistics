# Phase 7.7.1 — Enterprise Design System Requirements & Technology Evaluation

- **Status:** **PROPOSAL FOR GATE APPROVAL** (Exploration candidates — **not** finalized tokens or installed dependencies).
- **Mode:** **Operate** (high-density enterprise operational software; **Persuade** applies only to `/`).

---

## 1. Visual Identity Direction (Exploration Candidate)

Informed by SAP Fiori workflow clarity, Dynamics 365 navigation structure, Carbon component rigor, Linear typographic restraint, Stripe financial alignment, and Shopify Admin usability — without copying proprietary assets.

| Token Role | Candidate Value | Contrast / Notes |
| --- | --- | --- |
| Primary Blue | `#155EEF` | Strong operational accent; replaces `#5254e6` purple/indigo. |
| Deep Slate | `#101828` | Primary text & dark navigation shell. |
| App Canvas | `#F5F7FA` | Low-glare neutral workspace background. |
| Card / Panel Surface | `#FFFFFF` | Clean flat surface with `1px solid #E4E7EC` border (minimal shadow). |
| Secondary Text | `#475467` | High-legibility labels & metadata (verify ≥ 4.5:1 WCAG AA on both `#FFFFFF` and `#F5F7FA`). |
| Hairline Border | `#E4E7EC` | Replaces heavier `#d8dbe0` dividers; keep stronger border token for inputs (`WCAG 1.4.11` ≥ 3:1). |
| Success | `#067647` | Paired with soft green tint background. |
| Warning | `#B54708` | Paired with soft amber tint background. |
| Error / Danger | `#B42318` | Paired with soft red tint background. |

**Density Modes:**
- **Compact (default for tables/workbenches/admin):** `32px–34px` controls & rows, tight `12px–16px` card padding.
- **Comfortable (default for forms/RF/mobile touch):** `40px–44px` controls & rows (WCAG touch targets on tablets/phones).

---

## 2. Typography Exploration

| Candidate Font | Role / Fit | Local Hosting & Multilingual Notes |
| --- | --- | --- |
| **Inter** | Current declared font; crisp `tabular-nums`, strong UI legibility | Currently loaded from Google Fonts CDN (`index.html`); **bundle WOFF2 locally** via `@fontsource/inter` or `public/fonts/` for offline WMS reliability. |
| **IBM Plex Sans** | Excellent enterprise character & numeric clarity | Strong alternative to Inter for differentiating from generic SaaS; MIT/OFL licensed. |
| **Geist Sans** | Clean minimal aesthetic | Lower multilingual glyph maturity vs. Inter / IBM Plex. |
| **Noto Sans Devanagari** | **Required companion** for future Nepali (`NP`) text | Pair in fallback stack for Nepal addresses, names, and statutory labels. |

**Rules (independent of final font pick):**
- Eliminate arbitrary uppercase labels (reserve uppercase strictly for short acronyms/ISO codes like `USD`, `NPR`, `BOL`, `SKU`).
- Enforce `font-variant-numeric: tabular-nums` on **all** prices, weights, quantities, percentages, and IDs.
- Use consistent scale: Page Title `20px/600`, Section `15px/600`, Card/KPI Label `12px/500`, Body/Table `13px–14px/400`, KPI Figure `24px/600`.

---

## 3. Technology Stack Evaluation (Minimal & Coherent)

**Currently installed:** `react@19.2.0`, `react-dom@19.2.0`, `lucide-react@1.77.0`, `vite@7.2.2`, `typescript@5.9.3`, `vitest@4.0.8`, `@playwright/test@1.65.1`.

| Candidate | Recommendation | Rationale |
| --- | --- | --- |
| **Existing React + CSS Variables** | **KEEP & EVOLVE** | Low risk, zero churn; refactor `tokens.css` first and retire inline `<style>` blocks incrementally. |
| **Radix UI Primitives** | **RECOMMEND (selective)** | Accessible unstyled `Select`, `Popover`, `DropdownMenu`, `Dialog`, `Tabs`, `Tooltip` — fixes the 156 native `<select>` / focus / keyboard gaps with minimal bundle weight. MIT license. |
| **TanStack Table (`@tanstack/react-table`)** | **RECOMMEND** | Headless enterprise sorting, filtering, column visibility, pinning, resizing, pagination — pairs cleanly with existing React 19 & server-side pagination. MIT license. |
| **TanStack Virtual** | **DEFER (conditional)** | Add only if a specific live table/location tree exceeds ~500 client-rendered rows. |
| **shadcn/ui** | **ADAPT PATTERNS ONLY** | Copy-paste component patterns are useful, but full Tailwind+shadcn migration across 64 routes is unnecessarily disruptive. |
| **Tailwind CSS** | **DEFER / AVOID** | Introducing Tailwind alongside 58 KB of custom CSS + 24 inline `<style>` blocks creates two competing styling systems. Stay on clean CSS variables + modular CSS. |
| **React Hook Form + Zod** | **DEFER (selective)** | Evaluate for complex new/refactored forms (`CarrierMaster`, `Billing`, `DynamicForm`) only when refactoring them; existing forms already work & pass 185 Vitest tests. |
| **Lucide React** | **KEEP** | Already installed (`^1.77.0`) and wrapped in `AppIcon.tsx`. |
| **Apache ECharts** | **DEFER** | Keep existing 6 custom SVG charts (already tested & offline-safe); adopt ECharts only if future analytics require heavy zoom/brush/canvas performance. |
| **Storybook** | **DEFER** | Useful later for shared kit docs; not required before Phase 7.7.3 component consolidation. |
| **Playwright + `@axe-core/playwright`** | **RECOMMEND (Phase 7.7.2)** | Reuse existing `@playwright/test` `1.65.1`; add `@axe-core/playwright` for automated WCAG AA audits. |

---

## 4. Open Design Decisions (Before Prototype Approval)

1. Final primary font choice: **Inter (locally hosted)** vs. **IBM Plex Sans (locally hosted)**.
2. Whether **light sidebar** (`#FFFFFF` / `#F8FAFC`) or **deep slate sidebar** (`#101828`) is preferred for full-day operational comfort.
3. Whether **Compact** density should be the global desktop default with a user toggle to **Comfortable**.
4. Whether to adopt **Radix UI + TanStack Table** in Phase 7.7.3 before migrating routes.
