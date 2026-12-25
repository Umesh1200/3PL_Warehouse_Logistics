# Visual Studio One-Click Local Development Setup Guide

This guide explains how to run the complete **Nexus 3PL Warehouse & Logistics** stack (ASP.NET Core WebApi + React/Vite frontend + PostgreSQL 16 + Redis 7) directly from **Microsoft Visual Studio 2026** with **F5** or **Ctrl+F5**, without manually running terminal commands.

---

## 1. Prerequisites

| Component | Requirement | Notes |
| --- | --- | --- |
| **Visual Studio** | Visual Studio 2026 | Install workloads: **ASP.NET and web development** and **Node.js / JavaScript & TypeScript** (`.esproj` support). |
| **.NET SDK** | .NET 10+ SDK | Local verification machine currently runs `11.0.101`. |
| **Node.js & npm** | Node.js LTS+ / npm | Local verification machine currently runs Node `v26.3.0` / npm `11.16.0`. |
| **Database & Cache** | **Option A:** Local PostgreSQL 16 (`127.0.0.1:5432`) & Redis 7 (`127.0.0.1:6379`) **OR** **Option B:** Docker Desktop | Docker Desktop is **optional** when local PostgreSQL and Redis are already listening on ports `5432` and `6379`. |

---

## 2. Repository Startup Architecture

| File | Responsibility |
| --- | --- |
| `Warehouse3PL.slnx` | Solution containing `Warehouse3PL.WebApi.csproj` and `Nexus3PLFrontend.esproj`. |
| `Warehouse3PL.slnLaunch` | Defines shared multi-project startup profiles: **`Nexus 3PL — Full Stack`** and **`Nexus 3PL — Backend Only`**. |
| `src/Presentation/Warehouse3PL.WebApi/Properties/launchSettings.json` | Launches the API on `http://127.0.0.1:5000`, enables `NEXUS_VS_BOOTSTRAP=true`, and sets CORS origins for port `3001`. |
| `scripts/dev/bootstrap-local-stack.ps1` | Checks port `5000`; prefers already-running local PostgreSQL (`5432`) and Redis (`6379`); falls back to `docker compose up -d postgres redis` if either is not listening; runs `--migrate-db` when invoked standalone. |
| `src/UI/Nexus3PLFrontend/Nexus3PLFrontend.esproj` | Runs `npm run dev:vs` (`ShouldRunNpmInstall=true`, `ShouldRunBuildScript=false`). |
| `scripts/dev/start-frontend.mjs` | Verifies `vite` is installed, checks port `3001` is free with Windows PID diagnostics, spawns Vite HMR, and shuts down cleanly. |
| `src/UI/Nexus3PLFrontend/vite.config.ts` | Serves the frontend on `http://127.0.0.1:3001` (`strictPort: true`) and proxies `/api` requests to `http://127.0.0.1:5000`. |

---

## 3. Normal One-Click Startup

> **Working-tree note (`P761-F02`):** A clean checkout includes `Warehouse3PL.slnLaunch`. If your local working tree intentionally deleted `Warehouse3PL.slnLaunch`, either restore it or configure Visual Studio's **Multiple Startup Projects** manually to start `Warehouse3PL.WebApi` (profile: `Nexus 3PL — Full Stack (API)`) and `Nexus3PLFrontend`.

1. **Ensure database & cache are available** (choose one):
   - **Local services (no Docker needed):** Start local PostgreSQL 16 on `127.0.0.1:5432` and Redis 7 on `127.0.0.1:6379`.
   - **Docker Desktop:** Launch Docker Desktop and wait until the engine is running.
2. Open **`Warehouse3PL.slnx`** in Visual Studio 2026.
3. In the startup toolbar dropdown, select **`Nexus 3PL — Full Stack`**.
4. Press **`F5`** (with debugger) or **`Ctrl+F5`** (without debugger).

Visual Studio will automatically:
- Run `scripts/dev/bootstrap-local-stack.ps1`:
  - Verify port `5000` is available.
  - Detect local PostgreSQL (`5432`) and Redis (`6379`) and skip Docker if both are listening.
  - Otherwise verify Docker Desktop is running and start `postgres` and `redis` via `docker compose up -d postgres redis`, waiting for `pg_isready` and `redis-cli ping`.
- Apply pending EF Core migrations and seed development data when `NEXUS_VS_BOOTSTRAP=true`.
- Launch the API at `http://127.0.0.1:5000` (readiness endpoint: `http://127.0.0.1:5000/api/v1/health/ready`).
- Run `npm install` if needed (`.esproj`), verify port `3001` is free, and start the Vite frontend at `http://127.0.0.1:3001`.

The frontend waits on `/api/v1/health/ready` while cold startup, migrations, or seeding finish and automatically recovers once HTTP `200` with the expected ready payload is returned.

### Backend-Only Profile
Select **`Nexus 3PL — Backend Only`** to start only the ASP.NET Core API (`http://127.0.0.1:5000`) and Swagger UI without launching the React frontend.

---

## 4. Safety & External Gates

- **Monitoring background polling** remains disabled by default (`Monitoring:Enabled = false`).
- **External integrations** (CBMS, VCTS, carrier webhooks, outbound notifications) remain gated and do not transmit during local development.
- Automatic migrations and infrastructure bootstrap run **only** in Development when explicitly opted in (`NEXUS_VS_BOOTSTRAP=true`).

---

## 5. Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `STARTUP FAILED: Port 5000 is already in use` | Previous API instance or another service is bound to `5000`. | Stop the conflicting process shown in the diagnostic output or stop debugging in Visual Studio. |
| `Port 3001 is already in use` | Previous Vite process or another app is bound to `3001`. | Stop the Windows PID reported by `scripts/dev/start-frontend.mjs` and retry `F5`. |
| `Docker Desktop is not running and local PostgreSQL/Redis are not both listening` | Neither local PG/Redis (`5432`/`6379`) nor Docker Desktop is running. | Start local PostgreSQL + Redis, **or** start Docker Desktop and wait for the engine icon to turn steady, then press `F5`. |
| Missing `vite.js` / frontend dependencies | `node_modules` not yet installed. | Let Visual Studio run `ShouldRunNpmInstall` on build, or run `npm install` once inside `src/UI/Nexus3PLFrontend`. |
| Database schema mismatch | Pending EF Core migrations when using standalone launch. | Run `scripts/dev/bootstrap-local-stack.ps1` (without `-SkipMigrate`), which invokes `--migrate-db`. |
| `Nexus 3PL — Full Stack` missing in toolbar | `Warehouse3PL.slnLaunch` missing or removed locally. | Restore `Warehouse3PL.slnLaunch` from Git HEAD or set Multiple Startup Projects in Solution Properties. |

---

## 6. Verification Status

- `scripts/dev/bootstrap-local-stack.ps1` syntax verified cleanly (`PARSE_OK`) with local-PG/Redis detection and Docker Compose fallback.
- Interactive Windows Visual Studio 2026 **`F5` / `Ctrl+F5`** verification (**`VS-F04`**) remains **PENDING** manual developer execution before final release sign-off.
