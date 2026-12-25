# Phase 7.7.5 — Design Token Reference

Single authoritative source: `src/UI/Nexus3PLFrontend/src/design-system/primitives.css` and `semantic.css`.

## 1. Core Semantic Colors (Concept D)

| Semantic Token | Value | Purpose |
| --- | --- | --- |
| `--ds-bg-canvas` | `#f4f6f9` | Neutral application canvas |
| `--ds-bg-surface` | `#ffffff` | Primary content surface |
| `--ds-bg-surface-secondary` | `#f8fafc` | Table headers & subtle secondary fills |
| `--ds-nav-bg` | `#0f172a` | Deep slate navigation sidebar |
| `--ds-nav-bg-hover` | `#1e293b` | Sidebar hover surface |
| `--ds-nav-bg-active` | `#155eef` | Active navigation item |
| `--ds-brand-primary` | `#155eef` | Enterprise blue primary action |
| `--ds-brand-primary-hover` | `#0e4dce` | Hover state for primary actions |
| `--ds-brand-accent` | `#0f766e` | Restrained logistics teal accent |
| `--ds-text-primary` | `#0f172a` | Primary ink |
| `--ds-text-secondary` | `#475569` | Secondary & supporting text |
| `--ds-border-subtle` | `#e2e8f0` | Dividers & card outlines |
| `--ds-border-actionable` | `#64748b` | Input / actionable control borders |
| `--ds-border-focus` | `#155eef` | Keyboard focus indicator |

## 2. Shell Dimensions & Radii

| Token | Value |
| --- | --- |
| `--ds-shell-sidebar-width` | `240px` |
| `--ds-shell-sidebar-collapsed-width` | `64px` |
| `--ds-shell-topbar-height` | `52px` |
| `--ds-radius-control` | `6px` |
| `--ds-radius-surface` | `8px` |
| `--ds-radius-overlay` | `10px` |

## 3. Density Contracts

| Mode | Row Height | Control Height | Cell Pad (X/Y) | Touch Target |
| --- | ---: | ---: | ---: | ---: |
| `compact` (default desktop) | `36px` | `34px` | `12px / 6px` | `36px` |
| `comfortable` (forms/tablets) | `44px` | `40px` | `16px / 10px` | `40px` |
| `touch` (handhelds) | `52px` | `44px` | `16px / 12px` | `44px` |

## 4. Data-Honesty Evidence & Chart Tokens

- Evidence states: `--ds-evidence-missing-*`, `--ds-evidence-stale-*`, `--ds-evidence-restricted-*`, `--ds-evidence-zero-*`.
- SVG charts: `--ds-chart-series-1` through `6`, `--ds-chart-actual` (`#155eef`), `--ds-chart-planned` (`#0f766e`), `--ds-chart-variance-pos` (`#067647`), `--ds-chart-variance-neg` (`#b42318`), `--ds-chart-grid` (`#e2e8f0`), `--ds-chart-axis-text` (`#475569`).
