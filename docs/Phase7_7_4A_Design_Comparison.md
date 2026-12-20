# Phase 7.7.4A — Design Comparison (Concepts A, B, C vs. Concept D)

| Dimension | Existing App (`7.7.3`) | Concept A (Modern) | Concept B (Minimal) | Concept C (Ops) | **Concept D (Nexus3PL Enterprise)** |
| --- | --- | --- | --- | --- | --- |
| **Fonts** | CDN Inter | System UI | System UI | System UI | **Local OFL Inter + Noto Sans Devanagari** |
| **Header Chrome** | Dual rows + proto clutter | `56px` + subbar + proto badge | `52px` + subbar + proto badge | `46px` + subbar + proto badge | **Single `52px` row · zero proto clutter** |
| **Prototype Controls** | N/A | Inside header/dashboard | Inside header/dashboard | Inside header/dashboard | **Collapsed floating Inspector pill** |
| **Facility Data Scoping** | Single seeded facility | Mixed exceptions | Mixed exceptions | Mixed exceptions | **Strict `FAC-KTM1` ↔ `FAC-ORD1` isolation** |
| **Control Tower Chart** | Basic bars | Grouped bars + currency pill | Grouped bars + currency pill | Grouped bars + currency pill | **Actual vs Planned target line + table toggle (no currency pill)** |
| **Workflow Pipeline** | Static boxes | Static cards | Static strip | Static horizontal | **Clickable 5-stage pipeline w/ queue drawer** |
| **Combobox Key Nav** | Native `<select>` | Double-move bubbling bug | Double-move bubbling bug | Double-move bubbling bug | **Fixed single-step (`stopPropagation`)** |
| **Data Table (`1366×768`)** | `3` rows (colliding) | `7` rows | `6` rows | `9` rows | **`10` fully visible rows · pinned + resizable** |
| **`axe-core` Coverage** | `418` violations | Desktop only (`0`) | Desktop only (`0`) | Desktop only (`0`) | **Desktop + Tablet + Mobile (`24` scans, `0` violations)** |
| **Overall Enterprise Quality** | **`2.3 / 5`** | `4.50 / 5` | `4.39 / 5` | `4.57 / 5` | **`4.80 / 5` (recommended candidate)** |

> Final design selection belongs strictly to the project owner. Phase 7.7.5 remains **ON HOLD**.
