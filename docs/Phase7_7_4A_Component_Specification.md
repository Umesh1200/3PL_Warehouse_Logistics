# Phase 7.7.4A — Concept D Component Specification

- **Source:** `prototypes/phase-7-7-4/concept-d/components.js` + `theme.css`

## 1. Key Component Improvements Over Phase 7.7.4

| Component | Improvement Implemented in Concept D |
| --- | --- |
| **Searchable Combobox (Single & Multi)** | **Fixed event-bubbling double-move bug** (`e.stopPropagation()` on single authoritative `keydown` handler). Verified `1 ArrowDown = 1 option step`. Supports `ArrowUp/Down`, `Home`, `End`, `Enter`, `Escape`, `aria-activedescendant`, viewport-aware `is-up` flipping, and type-ahead filtering. |
| **Enterprise Data Table (`Inventory Balances`)** | Sticky header, **pinned left checkbox + SKU columns**, **pinned right `Actions` column**, **interactive drag-to-resize column handles** (`sku`, `name`), column visibility dialog, sorting, search, filter chips, bulk selection bar, `Compact` / `Comfortable` segmented toggle, row action menu trigger, detail drawer, and responsive mobile cards. |
| **Actual-vs-Planned Throughput Chart** | Responsive SVG column + dashed teal target polyline, hover tooltips, `Hide target` toggle, accessible **`Table` view toggle**, physical unit label (`units/hr`), **zero currency badge**. |
| **Split Button & Segmented Controls** | Primary split button (`Open modal` + drawer caret) and crisp segmented toggle (`Compact / Comfortable`, `Valid / Not found / Error`). |
| **Multi-Country Inputs** | Gregorian + Bikram Sambat dual display (`2026-12-20 · २०८३-०९-०५ BS`) and native Devanagari fallback rendering (`Noto Sans Devanagari`). |
| **Overlays & Focus Management** | Modal & right slide-over drawer with `Escape` dismissal, backdrop click close, and **verified focus restoration** to the triggering button. |
| **Floating Prototype Inspector** | Collapsed bottom-right pill keeping simulated production UI clean and unobstructed. |
