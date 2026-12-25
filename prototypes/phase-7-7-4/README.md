# Nexus3PL — Phase 7.7.4 Interactive Design Prototypes

Isolated, zero-dependency, offline-ready HTML/CSS/ES-module workspace containing **three genuinely distinct interactive enterprise UI concepts** built on shared deterministic synthetic fixtures.

## Quick Start (One-Click on Windows)

Double-click **`start-prototypes.bat`** (or run `node server.mjs` inside this folder).

- **Comparison Launcher:** `http://127.0.0.1:4180/`
- **Concept A — Modern Enterprise:** `http://127.0.0.1:4180/concept-a/`
- **Concept B — Premium Minimal:** `http://127.0.0.1:4180/concept-b/`
- **Concept C — Operational Enterprise:** `http://127.0.0.1:4180/concept-c/`

No PostgreSQL, Redis, ASP.NET WebApi, Docker, npm install, or internet connection required. Port `4180` is separate from production dev ports (`3001`, `4173`, `4174`, `5000`).

## Automated Verification (Isolated Playwright + axe-core)

From repository root:

```powershell
node prototypes/phase-7-7-4/tests/verify-prototypes.mjs
```

Verifies **`3` concepts × `8` core screens × `8` viewports = `192` primary combinations**, plus interactive assertions (combobox selection, inventory filtering/sorting/pagination/detail drawer, receiving barcode scan, dashboard 8-state honesty switch, master-data form validation, command palette), zero console errors, zero horizontal page overflow, and WCAG 2.2 AA `axe-core` checks. Screenshots & JSON summary are written to gitignored `prototypes/phase-7-7-4/test-results/`.

## Publish Curated GitHub Visual Evidence Package (Repeatable for Future UI Phases)

```powershell
node prototypes/phase-7-7-4/tests/publish-evidence.mjs --concept concept-d --out docs/visual-evidence/phase-7-7-4A
```

Generates a curated, sanitized PNG review package (core screens, 16 interaction states, responsive viewports, and before/after pairs), `manifest.json`, `verification-summary.json`, self-contained `gallery.html`, and GitHub-ready `README.md`.
