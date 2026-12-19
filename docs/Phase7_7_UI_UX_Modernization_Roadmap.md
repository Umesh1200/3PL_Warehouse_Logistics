# Phase 7.7 — Enterprise UI/UX Modernization Roadmap

- **Current Stage:** **Phase 7.7.0–7.7.1 Complete (Discovery & Planning Gate)**
- **Constraint:** Do **not** begin Phase 7.7.2 or application-wide UI refactoring until this discovery gate is accepted. Zero backend/DB/API changes planned.

---

## 1. Phased Execution Plan

| Stage | Scope | Primary Deliverables | Exit Criteria |
| --- | --- | --- | --- |
| **7.7.0–7.7.1** *(current)* | Discovery, audit, design requirements, Impeccable setup, QA plan | 6 Phase 7.7 docs + `PRODUCT.md` | Independent Discovery Gate approval |
| **7.7.2** | Automated Visual QA Harness | Playwright multi-viewport sweep (`8` sizes), `@axe-core/playwright`, overflow/overlap/console/API detector, synthetic fixtures, baseline screenshots | Green reproducible QA run producing JSON + PNG report |
| **7.7.3** | Design Tokens & Core Component Kit | Finalized `tokens.css` (`#155EEF`/`#101828`/density modes), local fonts (`Inter` or `IBM Plex Sans` + `Noto Sans Devanagari`), unified `<StatusBadge>`, `<Tabs>`, `<InlineAlert>`, `<Skeleton>`, `<ConfirmDialog>`, optional Radix primitives & TanStack Table `<DataTable>` | Zero regressions on existing 185 Vitest + 21 live E2E; `DESIGN.md` generated |
| **7.7.4** | Shell, Navigation & Auth (`Wave 1–2`) | Upgraded `AppShell`, collapsible searchable `Sidebar` (fixing label wrapping & excessive scroll), compact `DashboardPage` Control Tower header (shrinking hero banner), refreshed `LoginPage` | Verified at all 8 viewports; keyboard + role visibility green |
| **7.7.5** | Admin & Dynamic MDM (`Wave 3`) | `MetadataAdminPage`, `DynamicList`, `DynamicForm`, dedicated admin pages (`Users`, `Roles`, `Clients`, `Facilities`, `Carriers`, `Fleet`, `Integrations`, `Tax`) | All 43 admin/MDM routes unified, zero inline `<style>` in dynamic layer |
| **7.7.6** | Analytics & `P764-F01` (`Wave 4`) | Fix `ProfitabilityIntelligencePage` unstyled tab strip & duplicate `Refresh Data` button (`P764-F01`), standardize all 7 analytics pages & chart wrappers | All 7 analytics modules visually unified + live E2E green |
| **7.7.7** | Operations & Billing (`Wave 5`) | Inbound, Inventory, Outbound (5 pages + 16 modals/drawers), Transportation/Dispatch, Billing (6 tabs), Public `/` & `/track/:token` | Full workflow + scanner/tablet usability + 3/3 CI green |
| **7.7.8** | Final Visual Acceptance & Closure | Before/after comparison report, full regression sweep, Phase 7.7 closure | Independent Final UI Acceptance Gate |

---

## 2. Risk Assessment & Mitigations

| Risk | Likelihood | Mitigation |
| --- | --- | --- |
| Breaking live Playwright selectors (`data-testid`, labels, roles) | High | Preserve all existing `data-testid` attributes, accessible names, and modal focus lifecycle (`C01` fix). |
| Introducing two competing CSS systems | Medium | Avoid full Tailwind migration; stay on CSS variables + modular CSS. |
| Visual regressions across 34 dynamic MDM routes | Medium | Upgrade `DynamicList`/`DynamicForm` centrally and verify via Phase 7.7.2 sweep. |
| Offline/font-loading failures in warehouses | Medium | Bundle fonts locally (`WOFF2`), remove hard dependency on Google Fonts CDN. |
| Mixing UI polish with Phase 7.6 runtime fixes | Low | Keep backend, migrations, auth, and `Monitoring:Enabled = false` completely untouched. |

---

## 3. Deferred Product Decisions

- Command palette (`Ctrl+K`), saved grid views, bulk export, favorites/recent pages, and native-feeling mobile scanner mode are **out of scope** for pure visual modernization and require separate authorization if desired.
