# Phase 7.7.3 — Redesign Requirements & Migration Matrix (`7.7.4`–`7.7.18`)

- **Basis:** Verified `full-audit-phase773` evidence (`VQA-001`–`VQA-020`). Zero backend rewrites or DB migrations required.

| Stage | Scope | Priority Defects & Key Requirements | Dependencies |
| --- | --- | --- | --- |
| **7.7.4** | **Three Interactive Prototypes** | Concept A (Modern Enterprise), Concept B (Premium Minimal), Concept C (Operational Enterprise) per [Phase7_7_4_Interactive_Prototype_Design_Brief.md](Phase7_7_4_Interactive_Prototype_Design_Brief.md). | 7.7.3 approval |
| **7.7.5** | **Approved Design System** | Finalize tokens (replace `#5254e6` & glow shadows, remove forced uppercase rules), locally bundle WOFF2 font + `Noto Sans Devanagari`, WCAG AA contrast verification (`VQA-006`, `VQA-017`), emit `DESIGN.md`. | Selected prototype |
| **7.7.6** | **Shared Component Library** | Build/adopt `<TabBar>`, `<Button>` (dual density), `<SearchableSelect>` (Radix UI post-7.7.4), `<DataTable>` (TanStack Table post-7.7.4), `<EmptyState>`, `<ErrorState>`, fix `label-content-name-mismatch` (`VQA-008`), `target-size` (`VQA-014`), `scrollable-region-focusable` (`VQA-013`). | 7.7.5 |
| **7.7.7** | **App Shell & Auth** | Collapsible grouped sidebar + search + shortened labels (`VQA-012`), single `<h1>` (`VQA-010`), compact facility switcher, fix `GET /api/v1/schemas` cache/dedupe (`VQA-016`), fix `PUB-03` raw JSON 404 (`VQA-005`), refine `PUB-01`/`PUB-02`, fix `a.nav-link` touch targets (`VQA-007`). | 7.7.6 |
| **7.7.8** | **Dashboard / Control Tower** | Replace oversized dark hero with compact context bar, fix `0` / `100/100` vs `PROJECTIONS UNAVAILABLE` (`VQA-004`), fix orphaned `4+2` KPI grid (`VQA-020`), prioritize exceptions & queues. | 7.7.7 |
| **7.7.9** | **Admin & Master Data** | Fix `MDM-11` raw UUID + `"Chicago Central Hub"` (`VQA-011`), fix `+ + New ...` empty-state bug (`VQA-015`), fix typos & read-only `Close` (`VQA-018`), migrate `ADM-06/07` to `<TabBar>` (`VQA-002`), paginate/group `ADM-02` permissions (`VQA-020`), restrain pill badges across `MDM-01..32`. | 7.7.6 |
| **7.7.10** | **Warehouse & Inventory** | Fix **P1 `select-name`** on `OPS-01`/`OPS-02` (`VQA-001`), migrate `OPS-03` to `<DataTable>` fixing header collision & unstyled search input (`VQA-003`), enforce `tabular-nums`. | 7.7.6 |
| **7.7.11** | **Outbound & Transportation** | Single-line desktop filter bar + collapsible mobile filter drawer on `OPS-04` (`VQA-019`), clean `OPS-09` stretched `Refresh` button, keep Bikram Sambat dual dates crisp. | 7.7.6 |
| **7.7.12** | **Billing & Finance** | Single-line `<TabBar>` eliminating wrapped orphan tab (`VQA-020`), auto-select single authorized client, `tabular-nums` currency alignment. | 7.7.6 |
| **7.7.13** | **Analytics & Intelligence** | Migrate `AN-04`/`AN-05` to `<TabBar>` & remove duplicate `Refresh Data` (`VQA-002`), fix `360px` filter clipping (`VQA-009`), collapse long methodology walls into drawers. | 7.7.6 |
| **7.7.14** | **Responsive & Handheld** | Dedicated tablet/handheld ergonomics (`360×640`), compact headers, collapsible filters, `44px` touch targets on floor views. | 7.7.7–7.7.13 |
| **7.7.15** | **Accessibility & Performance** | Full `axe-core` WCAG 2.2 AA sweep targeting `0` P1/P2 violations; extend `:focus-visible` to all interactive elements; add `visual-qa-results/**` to Vite watcher ignore. | 7.7.14 |
| **7.7.16** | **Final Automated Visual QA** | Re-run full `64×8=512` matrix + interaction states + videos; promote verified captures to candidate baselines. | 7.7.15 |
| **7.7.17** | **Human UX Acceptance** | Manual stakeholder review across desktop, laptop, tablet, and handheld personas. | 7.7.16 |
| **7.7.18** | **Formal Closure** | Approve golden regression baselines, update `DESIGN.md`, prepare merge readiness. | 7.7.17 |
