# Phase 7.7.4 — Prototype Developer Guide

## 1. One-Click Launch (Windows)

Double-click:
```
C:\Code\3PL_Warehouse_Logistics\prototypes\phase-7-7-4\start-prototypes.bat
```

Or run manually from PowerShell:
```powershell
cd C:\Code\3PL_Warehouse_Logistics\prototypes\phase-7-7-4
node server.mjs
```

## 2. Local URLs (Port `4180`)

| Surface | URL |
| --- | --- |
| **Comparison Launcher** | `http://127.0.0.1:4180/` |
| **Concept A — Modern Enterprise** | `http://127.0.0.1:4180/concept-a/` |
| **Concept B — Premium Minimal** | `http://127.0.0.1:4180/concept-b/` |
| **Concept C — Operational Enterprise** | `http://127.0.0.1:4180/concept-c/` |

Port `4180` is isolated from production ports (`3001`, `4173`, `4174`, `5000`). Works 100% offline with zero PostgreSQL, Redis, ASP.NET WebApi, Docker, or npm install required.

## 3. Useful Interactive Tests

- **Control Tower Honesty:** Use the `Data state` dropdown on Dashboard to switch between `Live Synthetic Snapshot`, `Partial Evidence`, `Projections Unavailable`, `Stale Snapshot`, `Verified Zero Activity`, `Restricted Financial`, `Loading`, and `Error & Retry`.
- **Keyboard Command Palette:** Press **`Ctrl+K`** on any authenticated screen.
- **Barcode Receiving Scan:** Open `Inbound & Receiving`, type **`8901234560067`**, press `Enter` repeatedly — quantity increments and focus stays on the scanner field.
- **Independent State:** Each concept stores state in its own `localStorage` key (`nexus3pl_p774_concept-{a,b,c}_v1`). Click **Reset demo data** in the sidebar footer or **Reset all prototype data** on the launcher.
- **Export Design Preferences:** Scroll down on `http://127.0.0.1:4180/` and click **Export preferences JSON**.

## 4. Re-Run Automated Verification

```powershell
node prototypes/phase-7-7-4/tests/verify-prototypes.mjs
```

Results & screenshots (gitignored): `prototypes/phase-7-7-4/test-results/`.
