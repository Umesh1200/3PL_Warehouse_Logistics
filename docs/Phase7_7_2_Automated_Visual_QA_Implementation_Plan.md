# Phase 7.7.2 — Automated Visual QA Implementation Plan

- **Status:** **IMPLEMENTED — SEE [Phase7_7_2_Automated_Visual_QA_Infrastructure_Report.md](Phase7_7_2_Automated_Visual_QA_Infrastructure_Report.md)**
- **Foundation:** Reuse existing `@playwright/test` (`^1.65.1`) and `playwright.live.config.ts` / `e2e-live/` conventions; add `@axe-core/playwright` (devDependency only) during Phase 7.7.2.

---

## 1. Viewport Matrix (`8` Required Sizes)

| Class | Viewport | Target Persona / Scene |
| --- | --- | --- |
| Widescreen Desktop | `1920×1080` | Executive Control Tower, wide financial/analytics tables |
| Standard Desktop | `1440×900` | Admin, Billing, Carrier & Integration Hub |
| Laptop | `1366×768` | Operations manager / dispatch desk |
| Tablet Landscape | `1024×768` | Warehouse supervisor / receiving desk |
| Tablet Portrait | `768×1024` | Floor putaway / cycle count |
| Mobile Modern | `390×844` | Driver / mobile scanner workflow |
| Mobile Standard | `360×800` | Android warehouse handheld |
| Mobile Compact | `360×640` | Legacy compact floor device |

---

## 2. Automated Checks per Route × Viewport

Using **synthetic, non-confidential test data only** (never send real business data, credentials, tokens, or PII to external AI providers):

1. **Network & Runtime Health:** Zero uncaught `pageerror`, zero console errors, zero unexpected HTTP `>= 400` API responses (explicit allowlist for intentional `403`/`404` security tests).
2. **Horizontal Page Overflow vs. Intentional Table Scroll:** Fail when `document.documentElement.scrollWidth > window.innerWidth + 1`; explicitly permit `overflow-x: auto` inside marked data-grid containers (`.table-scroll-region`).
3. **DOM Layout Integrity:** Flag clipped text/buttons (`rect.right > container.right`), overlapping interactive controls, off-screen popovers/dropdowns, hidden primary actions, and empty SVG/chart containers.
4. **Loading & Settle Gate:** Wait for spinners/skeletons to settle (fail if stuck `> 10s`).
5. **Focus & Modal Usability:** Verify keyboard `Tab` reaches visible controls with focus outline, `Escape` closes modals/drawers, and focus restores cleanly.
6. **Accessibility (`@axe-core/playwright`):** Fail on `critical` / `serious` WCAG 2.1 AA violations (contrast, labels, landmarks, button names).
7. **Evidence Capture:** Full-viewport PNGs + optional Playwright trace/video on failure only, organized by `<wave>/<role>/<route>/<viewport>.png`, with JSON summary report and before/after diffs against approved baselines.

---

## 3. Role & Interaction-State Coverage

- **Roles:** `SuperAdmin` (full 64 routes), `ClientAdmin` (scoped isolation + redaction + hidden nav), `Staff` (restricted/authorized subsets where seeded), and unauthenticated public (`/`, `/login`, `/track/:token`).
- **Interaction States:** Default populated, empty/no-data (`No Active Inventory` / `Cost Unavailable`), error/retry recovery, open modal/drawer, open dropdown menu, active tab switch (`Analytics` & `Billing`).

---

## 4. Acceptance Criteria for Phase 7.7.2

- Runs deterministically against local Docker PG 16 + Redis 7 + WebApi + Vite (synthetic data only).
- Produces machine-readable JSON defect report + categorized screenshot baselines under a gitignored output directory (approved golden baselines committed separately).
- Documents clear triage rules distinguishing **real defects** (overflow, contrast, `P764-F01` unstyled tabs) from **intentional design behaviors** (`overflow-x: auto` tables, `Restricted`/`No Data` states).
- Zero modifications to backend APIs, DB schemas, or production authentication gates.
