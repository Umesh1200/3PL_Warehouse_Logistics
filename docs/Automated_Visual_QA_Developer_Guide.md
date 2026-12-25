# Automated Visual QA — Developer Guide

## 1. Prerequisites
- Running local PostgreSQL 16 (`127.0.0.1:5432`) and Redis 7 (`127.0.0.1:6379`) (Docker Compose or local services).
- Running ASP.NET Core WebApi (`http://127.0.0.1:5000`, `/api/v1/health/ready` returning `200`).
- Running React/Vite frontend (`http://127.0.0.1:3001`).
- Node.js & npm dependencies installed inside `src/UI/Nexus3PLFrontend`.
- Environment variables for live authenticated runs (**never hardcoded in QA scripts**):
  - `QA_SUPERADMIN_EMAIL` (defaults to `admin@3pllogistics.com`)
  - `QA_SUPERADMIN_PASSWORD` (required for authenticated specs; obtain locally from `DbInitializer.cs` or secret store)
  - `QA_CLIENTADMIN_EMAIL` (defaults to `client.admin@apexretail.com`)
  - `QA_CLIENTADMIN_PASSWORD` (optional; enables ClientAdmin isolation check)

## 2. Commands (from `src/UI/Nexus3PLFrontend`)

| Command | Purpose |
| --- | --- |
| `npm run qa:visual:selftest` | Runs isolated positive/negative detector self-tests (`0` live backend required). |
| `npm run qa:visual:smoke` | Runs 4 smoke routes × 2 viewports (`desktop-standard`, `mobile-standard`). |
| `npm run qa:visual` | Runs the 10-route live pilot across all **8 viewports** (`80` captures + ClientAdmin check). |
| `npm run qa:visual:full` | Runs all **64 manifest routes** × **8 viewports**. |
| `npm run qa:visual:desktop` | Pilot routes on desktop viewports (`1920`, `1440`, `1366`). |
| `npm run qa:visual:mobile` | Pilot routes on tablet/mobile/handheld viewports (`1024`, `768`, `390`, `360`). |
| `npm run qa:visual:accessibility` | Pilot/smoke with `@axe-core/playwright` WCAG 2.2 AA enabled. |
| `npm run qa:visual:record` | Smoke flow with video recording (`VISUAL_QA_VIDEO_MODE=on`). |
| `npm run qa:visual:report` | Prints path to the latest local HTML report (`visual-qa-results/<run-id>/report.html`). |

## 3. PowerShell Launcher (`scripts/qa/run-visual-qa.ps1`)
```powershell
powershell -ExecutionPolicy Bypass -File scripts/qa/run-visual-qa.ps1 -SelfTest
powershell -ExecutionPolicy Bypass -File scripts/qa/run-visual-qa.ps1 -Smoke
powershell -ExecutionPolicy Bypass -File scripts/qa/run-visual-qa.ps1 -Full -Mode audit
powershell -ExecutionPolicy Bypass -File scripts/qa/run-visual-qa.ps1 -Report
```
Visual Studio users can invoke this script as an **External Tool** without modifying `Warehouse3PL.slnx` or `Warehouse3PL.slnLaunch`. Visual QA never runs automatically on `F5`.

## 4. Output Structure (`visual-qa-results/<run-id>/`, gitignored)
- `summary.json`, `defects.json`, `coverage.json`
- `report.html` (self-contained offline viewer)
- `screenshots/<persona>/<routeId>/<viewportId>/<state>.png`
- `ai-review/manifest.json` & `ai-review/prompt.md`
- `playwright-artifacts/` (retain-on-failure traces/videos)

## 5. Privacy & Safety
- Never commit `visual-qa-results/` (already gitignored).
- Never use real customer/production data.
- Request URLs in reports strip query strings to avoid leaking tokens.
- Existing screenshots are always marked `discovery-only-not-approved` and are never silently promoted to approved regression baselines.
