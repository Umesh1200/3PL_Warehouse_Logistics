# Phase 7.7.4 — Interactive Prototype Design Brief

- **Status:** **BRIEF ONLY — DO NOT IMPLEMENT DURING PHASE 7.7.3**
- **Goal:** Build **three genuinely distinct interactive HTML/React prototypes** using identical synthetic data so stakeholders can choose one unified direction before Phase 7.7.5 locks tokens and installs Radix UI / TanStack Table.

---

## 1. Three Prototype Directions

| Concept | Aesthetic & Positioning | Sidebar & Surface | Typography & Density | Reference Principles |
| --- | --- | --- | --- | --- |
| **Concept A — Modern Enterprise** | Structured, precise, restrained business console | Deep slate sidebar (`#101828`), light neutral workspace (`#F5F7FA`), crisp `1px solid #E4E7EC` cards, `#155EEF` primary blue | `Inter` (local WOFF2), comfortable `36px` controls, balanced padding | SAP Fiori clarity, Dynamics 365 structure, IBM Carbon rigor |
| **Concept B — Premium Minimal** | Calm, refined, low-chrome editorial precision | Light sidebar (`#FFFFFF` / `#F8FAFC`), subtle hairline borders, monochrome slate accent with surgical blue focus/CTA | `Inter` or `IBM Plex Sans`, airy spacing, strong typographic hierarchy, ultra-restrained badges | Linear restraint, Stripe Dashboard numeric precision |
| **Concept C — Operational Enterprise** | High-density warehouse command center for daily power users | Compact collapsible slate rail (`220px` / `60px` icon rail), flat hairline-divided sheets (minimal cards), keyboard shortcuts | `IBM Plex Sans`, `tabular-nums` everywhere, `32px` compact desktop rows / `44px` touch toggle | Modern Tier-1 WMS / Shopify Admin speed |

---

## 2. Mandatory Screens & Components in All 3 Prototypes

Every concept must implement the **exact same interactive surface** for fair side-by-side comparison:
1. Login experience (no purple glow; dev-only shortcut hint clearly styled).
2. Application shell (collapsible grouped sidebar, nav filter input, breadcrumbs, single `<h1>`).
3. Warehouse selector (searchable non-native dropdown showing code, name, country, timezone).
4. Operational dashboard / Control Tower (compact context bar, truthful `Unavailable`/`—` vs live KPI toggle, Bottleneck Diagnostics, hourly pacing chart).
5. Inventory table (`Stock on Hand` with sorting, filtering, right-aligned `tabular-nums`, row actions, horizontal scroll cue).
6. Master-data form & validation (required/invalid/disabled/read-only states, consistent `Save`/`Cancel` footer).
7. Searchable dropdown & multi-select (keyboard navigable, long-option truncation, touch friendly).
8. Advanced filter bar (desktop inline + collapsible mobile drawer).
9. Modal & slide-over detail drawer (focus trap, `Escape`, `Close` on read-only views).
10. Status indicators, notifications, loading skeleton, empty state (single `+`), and friendly `404` error state.
11. Responsive viewports tested at `1440×900`, `1366×768`, `768×1024`, and `360×640`.

---

## 3. Shared Synthetic Scenario Dataset (Fair Comparison)

Use identical non-confidential fixtures across A, B, and C:
- **Facilities:** `FAC-KTM1 — Kathmandu Fulfillment (NP · Asia/Kathmandu · NPR · BS 2083-09-05)` and `FAC-ORD1 — Chicago Central Hub (US · America/Chicago · USD)`.
- **Long-text stress items:** `APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE`, `Himalayan Specialty Export & Cold-Storage Logistics Pvt. Ltd.`.
- **Honesty state toggle:** `Live Snapshot` vs `Projections Unavailable` (demonstrating `—` / `Health Unavailable` rather than `0` / `100/100`).
- **Evaluation Scorecard:** Compare A, B, and C on the exact same 14-category Phase 7.7.3 rubric (baseline average **`2.3 / 5`**).
