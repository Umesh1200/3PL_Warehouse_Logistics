# Automated Visual QA — AI-Assisted Visual Review Workflow

## 1. Zero-Subscription Local-First Design
Routine deterministic checks run **entirely locally** with zero AI API calls:
- Layout & overflow inspection (`e2e-visual/detectors/layoutDetector.ts`)
- Runtime & network health (`e2e-visual/detectors/runtimeDetector.ts`)
- WCAG 2.2 AA automation (`e2e-visual/detectors/accessibilityDetector.ts` via `@axe-core/playwright`)
- Route drift detection against `App.tsx` + `ADMIN_SCHEMA_ROUTES`

## 2. Quota-Efficient AI Handoff (`ai-review/`)
Each live run generates:
- `visual-qa-results/<run-id>/ai-review/manifest.json` — Summary, **root-cause-grouped issues** (collapses identical shared-component findings across all 64 routes), and **up to 24 priority representative screenshots** (failed/flagged + `desktop-standard` + `mobile-standard`).
- `visual-qa-results/<run-id>/ai-review/prompt.md` — Ready-to-paste structured prompt compatible with the installed Impeccable skill (`/impeccable critique` and `/impeccable audit`).

## 3. Ten Reviewer Dimensions
1. Enterprise visual quality (restrained palette vs. generic purple/indigo SaaS look).
2. Typography & information hierarchy (sentence case, `tabular-nums`).
3. Responsive layout quality (`1920` down to `360×640` handheld).
4. Component consistency (tabs, buttons, badges, inputs, modals).
5. Data-table usability (density, sticky headers, horizontal scroll containment).
6. Form usability (dropdowns, validation clarity, Save/Cancel consistency).
7. Warehouse operational efficiency (clicks, scanability, touch targets).
8. Dashboard & analytics presentation (hero size, empty/unavailable honesty, charts).
9. Accessibility observations (contrast, focus visibility, keyboard order).
10. Generic AI-generated visual anti-patterns (decorative clutter, repetitive cards, heavy shadows/radii).

## 4. Privacy & Evidence Rules
- Only synthetic, non-confidential test data may be reviewed.
- Never transmit screenshots containing real business data, credentials, tokens, or personal information to external AI providers without explicit authorization.
- Reviewers must cite exact screenshot paths and separate **confirmed defects** from **subjective design preferences**.
- Never claim AI visual review occurred when only DOM inspection or screenshot capture ran.
