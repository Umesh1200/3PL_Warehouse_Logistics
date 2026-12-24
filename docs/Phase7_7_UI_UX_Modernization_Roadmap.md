# Phase 7.7 — Enterprise UI/UX Modernization Roadmap

- **Current Stage:** **Phase 7.7.17 — Manual UX Acceptance (COMPLETE — HOLD AT HUMAN UX ACCEPTANCE GATE)**
- **Accepted Discovery Baseline:** `2353366bebb27399b625cbcca32e7736778f80c2` (`7.7.0` & `7.7.1` formally accepted)
- **Accepted Visual QA Audit Baseline:** `f767b8f95242aeced53cac0cecd3c4aea5ca0768` (`7.7.3`: `64×8=512`, `20` distinct `VQA-*`, `2.3/5`)
- **Constraint:** Preserve the exact approved sequence below. Developer must approve Concept D (or hybrid) before `7.7.5`. Zero backend/DB/API changes planned.

---

## 1. Approved Modernization Sequence (`7.7.0`–`7.7.18`)

| Stage | Title | Status |
| --- | --- | --- |
| **7.7.0** | Enterprise UI/UX discovery | **ACCEPTED** (`2353366`) |
| **7.7.1** | Impeccable configuration | **ACCEPTED** (`2353366`) |
| **7.7.2** | Automated Visual QA infrastructure | **ACCEPTED** (`d46809e`; CI #4 auth secret pending) |
| **7.7.3** | Existing application visual defect baseline | **ACCEPTED** (`f767b8f`) |
| **7.7.4 / 7.7.4A** | Interactive prototypes (A/B/C + accepted **Concept D** foundation) | **ACCEPTED & CLOSED** (`F01–F10`, `R01`, `R02-FINAL`; `495c734`) |
| **7.7.5** | Approved enterprise design system | **ACCEPTED & CLOSED** (`60d402a` / CI `50828298789` & `50828298803` GREEN) |
| **7.7.6** | Shared enterprise component library | **ACCEPTED & CLOSED** (`511a5e4` / `75579d6`; CI `51067205115`, `51068174837`, `51066869797` SUCCESS) |
| **7.7.7** | Application shell, navigation and authentication | **ACCEPTED & CLOSED** (`23de53c`; CI `51518895245` 3/3 GREEN incl. `21/21` live E2E; Visual QA `51511776686` SUCCESS) |
| **7.7.8** | Dashboard and Control Tower | **ACCEPTED & CLOSED** (`a68c393`; CI `51525250241` 3/3 GREEN; `VQA-004`, `VQA-010`, `VQA-013`, `VQA-020` fixed) |
| **7.7.9** | Master data and administration | **ACCEPTED & CLOSED** (`3da77a1` + `b5908c8` `.first()` fix; Visual QA `51533407843` SUCCESS; CI `51537928601` 3/3 GREEN) |
| **7.7.10** | Warehouse and inventory operations | **ACCEPTED & CLOSED** (`b5908c8`; CI `51537928601` 3/3 GREEN incl. `21/21` live E2E; `242/242` Vitest; `8/8` WCAG 2.2 AA PASS) |
| **7.7.11** | Outbound and transportation | **ACCEPTED & CLOSED** (`7dfc0c1`; CI `51541383528` 3/3 GREEN incl. `21/21` live E2E; `244/244` Vitest; `8/8` WCAG 2.2 AA PASS) |
| **7.7.12** | Billing and finance | **ACCEPTED & CLOSED** (`c9c80bc` + `16e055b`; CI `51553001862` 3/3 GREEN incl. `21/21` live E2E; `Scope Gen #N` removed in UI de-clutter pass) |
| **7.7.13** | Analytics and decision intelligence | **ACCEPTED & CLOSED** (`16e055b`; CI `51553001862` 3/3 GREEN incl. `21/21` live E2E; UI de-clutter pass removed duplicate headers/pills/banners & balanced KPI grids; `37/37` files / `248/248` Vitest; `9/9` WCAG 2.2 AA PASS) |
| **7.7.14** | Responsive and handheld optimization | **ACCEPTED & CLOSED** (`0a3711e`; CI `51562400994` 3/3 GREEN incl. `MDM-2.6 Live Backend Playwright E2E`; Visual QA `51562400957` SUCCESS) |
| **7.7.15** | Accessibility and performance | **ACCEPTED & CLOSED** (`64cb20a`; CI `51564769381` SUCCESS + Visual QA `51564769418` SUCCESS) |
| **7.7.16** | Consolidated automated visual QA | **ACCEPTED & CLOSED** (`f94e9e1`; CI `51584341913` 3/3 GREEN + Visual QA `51584342000` SUCCESS) |
| **7.7.17** | Manual UX acceptance | **COMPLETE — HOLD AT HUMAN UX ACCEPTANCE GATE** (last 3 P2s eliminated via `CT-01` `select.ct-select` mobile fix verified `390×844`/`360×640` `axe=0`; `288` cumulative / `42` Batch 8 `incomplete` axe checks triaged; multi-device inspection complete; **persona, HID scanner, screen-reader & golden-baseline sign-offs marked `PENDING HUMAN SIGN-OFF`**) |
| **7.7.18** | Formal closure and merge readiness | NOT STARTED |

---

## 2. Approved Preliminary Design & Technology Decisions

- **Primary font:** **Inter** preferred (with **IBM Plex Sans** available for prototype comparison in `7.7.4`).
- **Multilingual font:** **Noto Sans Devanagari** for Nepali support.
- **Sidebar theme:** Deep slate preferred; light alternative evaluated during `7.7.4` prototypes.
- **Density:** Compact desktop grids; comfortable form controls; touch-friendly tablet, mobile, and handheld interfaces.
- **Retained core stack:** React 19, TypeScript, Vite 7, CSS variables, Lucide React, and existing SVG charts (pending evaluation).
- **Approved for Phase 7.7.2:** `@axe-core/playwright` (`devDependency` only).
- **Approved selectively AFTER prototype selection (`7.7.4`):** Radix UI primitives and TanStack Table (**do not install yet**).
- **Design tokens & typography:** **Not finalized yet** (finalized in `7.7.5`).

---

## 3. Risk Assessment & Mitigations

| Risk | Likelihood | Mitigation |
| --- | --- | --- |
| Breaking live Playwright selectors (`data-testid`, labels, roles) | High | Preserve existing `data-testid` attributes, accessible names, and `Modal.tsx` focus lifecycle (`C01`). |
| Mixing discovery captures with approved baselines | High | Enforce explicit `discovery-only-not-approved` status until `7.7.5`/`7.7.16`. |
| Competing CSS systems | Medium | Avoid Tailwind migration; evolve CSS variables + modular CSS. |
| Offline/font-loading failures in warehouses | Medium | Bundle WOFF2 fonts locally during `7.7.5`. |
| Mixing UI work with Phase 7.6 runtime fixes | Low | Keep backend, migrations, auth, and `Monitoring:Enabled = false` untouched. |
