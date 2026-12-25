# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Multi-role 3PL teams operating and monitoring fulfillment centers across multiple countries and client tenants:
- **Warehouse floor staff** executing receiving, putaway, directed picking, packing, and shipping tasks (often on tablets or mobile devices).
- **Operations managers & dispatchers** overseeing Control Tower health, waves, fleet/drivers, carriers, monitoring alerts, and decision intelligence.
- **Billing, finance & platform administrators** managing master data (MDM), rate cards, invoicing, credit notes, tax rules, credentials/integrations, and RBAC.
- **Scoped client tenants** checking their own inventory, orders, shipments, and billing without visibility into other tenants or internal 3PL labor/profitability data.

## Product Purpose

Nexus3PL provides a single multi-tenant, multi-country warehouse and logistics operations platform spanning inbound receiving through outbound dispatch, carrier/fleet management, billing & statutory readiness, and decision intelligence. Success means accurate, auditable operations with strict database-authoritative isolation across tenants, facilities, and roles.

## Positioning

Combines end-to-end 3PL operational execution (WMS + dispatch + billing) with multi-country statutory/currency awareness (Nepal NPR/VAT/Bikram Sambat & US USD), native currency-partitioned analytics, and fail-closed RBAC where restricted or unavailable metrics are explicitly disclosed rather than hidden behind misleading zeros.

## Operating Context

- Enterprise web portal (`src/UI/Nexus3PLFrontend`, React 19 + Vite 7 + TypeScript) backed by ASP.NET Core WebApi, PostgreSQL 16, and Redis 7.
- 64 routes across Public/Auth, Control Tower, 7 Phase 7.5 Analytics modules, Operational Workflows (Inbound, Inventory, Outbound, Transportation, Billing), Dedicated Admin consoles, and 34 dynamic metadata-driven MDM/Policy routes.
- Warehouse teams operate across timezones (e.g., `America/Chicago`, `Asia/Kathmandu`) and device sizes (desktop command centers, tablets, phones).

## Capabilities and Constraints

- Preserve all 64 routes, existing RBAC/permission guards, tenant/facility isolation, and role-based redaction (`Restricted`, `Unavailable`, `No Data` — never substituting unavailable data with `0`).
- Analytics and Decision Intelligence remain strictly **advisory-only** (never mutate stock balances, wave plans, carrier contracts, alert lifecycles, or financial ledgers).
- External production integrations (CBMS, VCTS, carrier APIs, outbound notifications) and `Monitoring:Enabled` remain gated/disabled in local development.
- Do not embed privileged backend credentials in frontend source or production bundles.
- Production builds must strip development-only login shortcuts.

## Brand Commitments

- Keep the **Nexus3PL** product name, logo marks (`src/UI/Nexus3PLFrontend/src/assets/logo-full.svg`, `logo-mark.svg`), multi-country (Nepal/US) terminology, and advisory/honesty banners.

## Evidence on Hand

- Live React/Vite app at `src/UI/Nexus3PLFrontend` with 26 Vitest files (`185` tests) and 14 live-backend Playwright E2E specs.
- Real PostgreSQL-backed screenshots captured during Phase 7.6 (e.g., `app_dashboard.png`, `app_analytics_inventory.png`, `app_analytics_profitability.png`, `app_billing.png`, `app_admin_countries.png`, `app_admin_integrations.png`).
- Noted non-blocking P2 polish item from Phase 7.6: `/app/analytics/profitability` tab strip styling and duplicate Refresh button (`P764-F01`).

## Product Principles

1. **Truthful operational state over optimism** — clearly distinguish `No Data`, `Unavailable`, `Stale`, and `Restricted` from measured zeros.
2. **Role-scoped clarity** — surface only the navigation and actions authorized for the active user, tenant, and facility.
3. **Scanability for fast operations** — dense operational and analytical screens must remain easy to scan under time pressure.
4. **Consistency across 64 routes** — shared layout patterns, tabs, filters, badges, and buttons across core ops, analytics, and MDM admin.

## Accessibility & Inclusion

- Target **WCAG AA** color contrast, full **keyboard navigation** (including focus management in modals and drawers), and **mobile/tablet usability** for warehouse floor staff.
