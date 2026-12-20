# Phase 7.7.4A — Concept D (Nexus3PL Enterprise) Design Report

- **Status:** **COMPLETE — HOLD AT PHASE 7.7.4A INDEPENDENT VISUAL DESIGN ACCEPTANCE GATE**
- **Repository:** `Umesh1200/3PL_Warehouse_Logistics`
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Starting Baseline SHA:** `1cd2831eeba4da6922f63a4818709a6df226ad53`
- **Standalone URL:** `http://127.0.0.1:4180/concept-d/`
- **Comparison Launcher URL:** `http://127.0.0.1:4180/` (Concepts A, B, C preserved intact)

---

## 1. Design Principles Synthesized

| Reference | Principle Adopted in Concept D | Why It Fits Nexus3PL |
| --- | --- | --- |
| **Linear** | Sentence-case typography, minimal hairline borders, single consolidated `52px` topbar | Cuts visual noise and keeps prolonged shift sessions calm |
| **Stripe Dashboard** | Unified flat horizontal KPI band with `tabular-nums`, crisp data-table alignment | Makes quantities, targets, and financial partitions immediately scannable |
| **SAP Fiori / Dynamics 365** | Deep slate collapsible sidebar (`240px↔64px`), grouped domain IA, `Ctrl+K` command palette | Supports 64 routes across multi-role teams without flat-list overload |
| **IBM Carbon** | Operational density (`Compact`/`Comfortable` toggle), keyboard-first focus/scanner workflows | Maximizes warehouse floor & laptop (`1366×768`) productivity |

---

## 2. Visual System & Local Font Assets

- **Locally Bundled OFL 1.1 Variable Fonts (zero external runtime CDN):**
  - `prototypes/phase-7-7-4/assets/fonts/inter-latin-wght-normal.woff2` (`48 KB`) — verified loaded via `document.fonts`
  - `prototypes/phase-7-7-4/assets/fonts/noto-sans-devanagari-wght-normal.woff2` (`120 KB`) — verified rendering Nepali script (`काठमाडौँ गोदाम केंद्र`, `२०८३-०९-०५ BS`)
  - License notice: `prototypes/phase-7-7-4/assets/fonts/LICENSES.md`
- **Palette Tokens:** Primary `#155EEF` (operational blue), Secondary `#0F766E` (teal target/analytics line), Sidebar `#0F172A` (deep slate), Canvas `#F4F6F9`, Surface `#FFFFFF`, Hairline `#E2E8F0`. **Zero purple/indigo gradients, zero glow shadows.**

---

## 3. Production-Clean Shell & Floating Prototype Inspector

- Consolidated excessive horizontal header bars into **one single `52px` topbar** containing: searchable Facility Switcher (`FAC-KTM1` / `FAC-ORD1` with country & timezone), inline breadcrumb, `Ctrl+K` Command Palette, Notifications, and Sign-out.
- Moved **all prototype-only controls** (8-state evidence switch, Reset Data, Compare A/B/C/D link) **outside** the simulated production interface into a **collapsed floating bottom-right `Inspector` pill**.

---

## 4. Control Tower & Facility-Scoped Honesty

- **Strict Facility Isolation:** Switching `FAC-KTM1` (Kathmandu, NP, `NPR`, `Asia/Kathmandu`, `2083-09-05 BS`) ↔ `FAC-ORD1` (Chicago, US, `USD`, `America/Chicago`, Gregorian) updates **all** KPIs, exceptions, currency, timezone, inventory (`24` rows each), receiving ASN lines, throughput chart, and 5-stage workflow pipeline. **Zero Chicago exceptions appear under Kathmandu.**
- **Upgraded Throughput Visualization:** Responsive **Actual-vs-Planned Target SVG chart** (blue columns + dashed teal target line, interactive tooltips, `Hide target` toggle, **`Table` toggle**, **zero currency badge on physical units/hr**).
- **5-Stage Clickable Pipeline:** `Receiving → Putaway → Picking → Packing → Dispatch` with queue depth, wait time, status, and slide-over detail drawer.
- **All 8 Evidence States Preserved:** `Live`, `Partial`, `Unavailable`, `Stale`, `Verified Zero`, `Restricted`, `Loading`, `Error & Retry` — missing evidence renders `—` / `Health unavailable`, never `0` or `94/100`.
