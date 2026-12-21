# Phase 7.7.5 — Legacy Style Migration Map

## 1. Legacy Stylesheet Inventory (`src/UI/Nexus3PLFrontend/src/styles/`)

6 existing stylesheets (`tokens.css`, `base.css`, `dashboard.css`, `analytics.css`, `billing.css`, `outbound.css`) contain **122 hardcoded hex color declarations**. No module stylesheets were rewritten in Phase 7.7.5 to prevent unintended visual regressions during foundation setup.

## 2. Legacy-to-Production Token Mapping

| Legacy Variable (`src/styles/tokens.css`) | Production Token (`--ds-*`) | Migration Phase |
| --- | --- | --- |
| `--brand-primary` (`#5254e6` indigo) | `--ds-brand-primary` (`#155eef` enterprise blue) | 7.7.6–7.7.7 |
| `--brand-accent` (`#0284c7`) | `--ds-brand-accent` (`#0f766e` teal) | 7.7.6–7.7.8 |
| `--brand-navy-900` (`#0f172a`) | `--ds-nav-bg` (`#0f172a`) | 7.7.7 |
| `--bg-app` (`#f5f5f9`) | `--ds-bg-canvas` (`#f4f6f9`) | 7.7.7 |
| `--bg-card` (`#ffffff`) | `--ds-bg-surface` (`#ffffff`) | 7.7.6 |
| `--border-subtle` (`#d8dbe0`) | `--ds-border-subtle` (`#e2e8f0`) | 7.7.6 |
| `--border-actionable` (`#64748b`) | `--ds-border-actionable` (`#64748b`) | 7.7.6 |
| `--text-main` (`#233446`) | `--ds-text-primary` (`#0f172a`) | 7.7.6 |
| `--text-muted` (`#546577`) | `--ds-text-secondary` (`#475569`) | 7.7.6 |
| `--font-family` | `var(--ds-font-sans)` (**migrated in 7.7.5**) | **7.7.5 (DONE)** |
| `--status-success-*` / `--status-warning-*` / `--status-danger-*` / `--status-info-*` | `--ds-status-*` | 7.7.6 |
| `--radius-sm` / `--radius-md` | `--ds-radius-control` (`6px`) / `--ds-radius-surface` (`8px`) | 7.7.6 |
| `--shadow-card` / `--shadow-dropdown` | `--ds-shadow-none` / `--ds-shadow-dropdown` | 7.7.6–7.7.8 |
