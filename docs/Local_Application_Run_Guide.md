# Local Application Run Guide — Nexus 3PL Warehouse & Logistics

This guide provides verified instructions for running the complete 3PL Warehouse & Logistics web application locally — either **one-click directly from Microsoft Visual Studio 2026 (`F5` / `Ctrl+F5`)** or via the command line — without requiring any external government (IRD CBMS, VCTS, NRB) or commercial courier credentials.

All commands, ports, URLs, launch profiles, and default development accounts below are verified directly against the repository configuration (`Warehouse3PL.slnx`, `Warehouse3PL.slnLaunch`, `Nexus3PLFrontend.esproj`, `scripts/dev/bootstrap-local-stack.ps1`, `docker-compose.yml`, `launchSettings.json`, `Program.cs`, `DbInitializer.cs`, and `vite.config.ts`).

---

## 1. One-Click Startup in Microsoft Visual Studio 2026 (Recommended)

### Required Visual Studio 2026 Workloads & Prerequisites
1. **Microsoft Visual Studio 2026** (or Visual Studio 2022 17.13+) with the following workloads installed via Visual Studio Installer:
   - **ASP.NET and web development** (includes .NET 10 SDK support)
   - **Node.js development** (or JavaScript and TypeScript language support for `.esproj` projects)
2. **.NET SDK 10.0**
3. **Node.js 20+** and **npm**
4. **Docker Desktop** (must be running before pressing `F5` / `Ctrl+F5`)

### First-Time Setup
1. Start **Docker Desktop** and wait until the Docker Engine reports running.
2. Open **`Warehouse3PL.slnx`** in Visual Studio 2026.
3. In the Visual Studio startup profile dropdown on the main toolbar, select **`Nexus 3PL — Full Stack`** (loaded automatically from the shared [Warehouse3PL.slnLaunch](../Warehouse3PL.slnLaunch) file).
4. Press **`F5`** (Start Debugging) or **`Ctrl+F5`** (Start Without Debugging).

### What Happens Automatically on `F5` / `Ctrl+F5`
1. **Infrastructure Bootstrap (`scripts/dev/bootstrap-local-stack.ps1`, guarded by `VsDevBootstrapGuard`):**
   - Runs **only** when the effective ASP.NET Core host environment is `Development` (`builder.Environment.IsDevelopment()`) **and** `NEXUS_VS_BOOTSTRAP=true` is explicitly opted in (Production, Staging, and ordinary CLI runs are never affected).
   - Verifies Docker Desktop is installed and running.
   - Checks port `5000` for conflicts before Kestrel binds.
   - Runs `docker compose up -d postgres redis` idempotently (pulls `postgres:16-alpine` and `redis:7-alpine` on first run; reuses existing containers and volumes on repeat runs without deleting or duplicating data).
   - Waits for PostgreSQL 16 (`pg_isready`) and Redis 7 (`redis-cli ping` → `PONG`) readiness.
2. **Database Migration & Seeding:**
   - Applies any pending EF Core migrations using the supported `--migrate-db` engine (`Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync`).
   - Runs idempotent `DbInitializer.SeedAsync()` (seeds countries, currencies, roles, `FAC-ORD1`, `APEX-001`, and dev accounts).
3. **Backend API (`http://127.0.0.1:5000`):**
   - Launches `Warehouse3PL.WebApi` with native C# debugging and breakpoint support, exposing `GET /api/v1/health/ready` (`HTTP 200 {"status":"ready"}` only after migrations and `DbInitializer.SeedAsync()` succeed; `HTTP 503` with a sanitized reason otherwise).
4. **Frontend Vite Dev Server (`http://127.0.0.1:3001` via `scripts/dev/start-frontend.mjs`):**
   - `Nexus3PLFrontend.esproj` automatically runs `npm install` if `node_modules` is missing (`ShouldRunNpmInstall=true`).
   - Runs `npm run dev:vs` (`scripts/dev/start-frontend.mjs`), which checks port `3001` for conflicts **before** spawning Vite's JS CLI (`node_modules/vite/bin/vite.js`) directly via `process.execPath` (Windows-safe, avoids `npm.cmd` `EINVAL`, propagates exit codes, and terminates Vite cleanly on shutdown with zero orphans).
   - Opens **`http://127.0.0.1:3001/login`** automatically in Edge or Chrome via `src/UI/Nexus3PLFrontend/.vscode/launch.json`.
   - **Cold-Startup Readiness Recovery:** If `/login` loads while startup is in progress (or if a subsequent sign-in hits a transient `502`/`503`/`504` or network failure), the login page validates `GET /api/v1/health/ready` strictly (requiring `HTTP 200` with `{"status":"ready"}`), displays a recoverable status banner, resumes automatic polling every 2.5 seconds (plus **Retry Now**), and clears both the banner and any stale startup error once readiness is restored.

### Backend-Only API & Swagger Debugging
To debug only the ASP.NET Core backend without starting the React frontend:
1. Select **`Nexus 3PL — Backend Only`** in the Visual Studio startup profile dropdown.
2. Press **`F5`** or **`Ctrl+F5`**.
3. Visual Studio bootstraps PostgreSQL 16 + Redis 7, applies pending migrations, starts the API on `http://127.0.0.1:5000`, and automatically opens **Swagger UI** at **`http://127.0.0.1:5000/`**.

### Safe Shutdown & Restart Procedures
- **Stop Debugging (`Shift+F5` or Stop button):** Cleanly stops both the ASP.NET Core backend (`:5000`) and Vite dev server (`:3001`). PostgreSQL 16 and Redis 7 containers remain running in Docker so the next `F5` starts in a few seconds with all database state preserved.
- **Restart (`Ctrl+Shift+F5`):** Rebuilds changed C# files and restarts cleanly; migrations and seeding are idempotent and will never reset or duplicate existing data.
- **Full Infrastructure Shutdown (Optional, End of Day):**
  ```bash
  docker compose stop postgres redis
  ```
  *(Use `docker compose down` to remove containers while preserving named volumes `postgres_data` and `redis_data`. Avoid `-v` unless you intentionally want to wipe your local database.)*

---

## 2. Manual CLI Startup (Preserved Workflow)

If you prefer running from the terminal outside Visual Studio, the original CLI workflow remains fully supported:

### Start PostgreSQL 16 and Redis 7
```bash
docker compose up -d postgres redis
```
*(Optional: you can also run `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/dev/bootstrap-local-stack.ps1` to start Docker services, wait for readiness, and run `--migrate-db` in one command.)*

### Configure Environment & Apply Migrations (PowerShell)
```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ConnectionStrings__DefaultConnection = "Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword"
$env:Redis__EnableRedis = "true"
$env:Redis__ConnectionString = "127.0.0.1:6379,abortConnect=false"
$env:Cors__AllowedOrigins__0 = "http://127.0.0.1:3001"
$env:Cors__AllowedOrigins__1 = "http://localhost:3001"

dotnet run --project src/Presentation/Warehouse3PL.WebApi/Warehouse3PL.WebApi.csproj -- --migrate-db
dotnet run --project src/Presentation/Warehouse3PL.WebApi/Warehouse3PL.WebApi.csproj --launch-profile http
```

### Start Frontend (Second Terminal)
```bash
cd src/UI/Nexus3PLFrontend
npm ci
npm run dev
```

---

## 3. Verified Local URLs

| Service | URL | Notes |
| :--- | :--- | :--- |
| **Frontend Website (Login)** | `http://127.0.0.1:3001/login` | Vite dev server with HMR; proxies `/api/*` → `http://127.0.0.1:5000` |
| **Backend API Base URL** | `http://127.0.0.1:5000` | Kestrel Development server |
| **Swagger UI** | `http://127.0.0.1:5000/` | Enabled in `Development`, served at root |
| **OpenAPI JSON** | `http://127.0.0.1:5000/swagger/v1/swagger.json` | Full v1 OpenAPI specification |
| **PostgreSQL 16** | `127.0.0.1:5432` | DB `warehouse3pl_db`, User `postgres`, Password `postgrespassword` |
| **Redis 7** | `127.0.0.1:6379` | Configuration invalidation & caching |

---

## 4. Safe Development Accounts

Seeded by `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Seed/DbInitializer.cs` for local development only:

| Role / UserType | Email | Password | Intended Use |
| :--- | :--- | :--- | :--- |
| **SuperAdmin (`Staff`)** | `admin@3pllogistics.com` | `Admin123!` | Full warehouse, master-data, multi-country, billing, fleet, and integration hub administration |
| **ClientAdmin (`Client` — Apex Retail)** | `client.admin@apexretail.com` | `Client123!` | Demonstrating tenant-scoped client portal access and RBAC boundaries |

> **Security Reminder:** Never use these seeded development credentials in staging or production environments. Development connection settings in `launchSettings.json` are never used in production builds. All external production integration gates (`ExternalConnectors:EnableLive*`) remain **disabled (`false`) by default**.

---

## 5. Recommended Demonstration Workflow

After signing in at `http://127.0.0.1:3001/login` as `admin@3pllogistics.com`:
1. **Multi-Country Master Data:** Inspect **Countries** (`/app/admin/countries`), **Currencies** (`/app/admin/currencies`), and **Facilities** (`/app/admin/facilities`) for `FAC-ORD1` (`US` / `USD`) and create or switch to a Nepal facility (`NP` / `NPR` / `Asia/Kathmandu`).
2. **Inbound & Putaway:** Run a receiving session (`/app/inbound/receiving`), execute directed putaway (`/app/inbound/putaway`), and verify stock balances (`/app/inventory/stock`).
3. **Outbound & Shipping:** Create/allocate an order (`/app/outbound/orders`), release a wave (`/app/outbound/waves`), pick into a tote (`/app/outbound/picking`), pack & label (`/app/outbound/packing`), and consolidate + issue BOL (`/app/outbound/shipping`).
4. **Fleet, Conditional VCTS & Tracking:** Configure drivers/vehicles/policies (`/app/admin/fleet`), assign fleet & evaluate VCTS readiness (`/app/transportation/dispatch`), and test revocable public tracking (`/track/<token>`).
5. **Billing & Tax:** Configure a Rate Card, run a Billing Period, issue an invoice (13% VAT + CBMS readiness for `NP`), and record payment (`/app/billing`).
6. **Client RBAC:** Sign out and log in as `client.admin@apexretail.com` (`Client123!`) to verify tenant isolation and restricted navigation.

---

## 6. Troubleshooting

| Symptom | Cause | Resolution |
| :--- | :--- | :--- |
| `STARTUP FAILED: Docker Desktop is not running` | Docker Desktop is stopped or still initializing | Start Docker Desktop, wait until the engine icon is green/running, and press `F5` again |
| `STARTUP FAILED: Port 5000 ... is already in use` | A previous API session or another service is listening on `:5000` | Stop the existing debug session (`Shift+F5`) or terminate the listed PID and press `F5` again |
| `Port 3001 is already in use` | `vite.config.ts` enforces `strictPort: true` on `3001` | Stop the previous Vite/Node process listening on `3001` and restart |
| `28P01: password authentication failed for user "postgres"` | Manual CLI run used `appsettings.json` (`Password=postgres`) instead of `docker-compose.yml` (`postgrespassword`) | Use the Visual Studio `Nexus 3PL — Full Stack` profile or export `ConnectionStrings__DefaultConnection` with `Password=postgrespassword` |
| `TD-01 migration aborted` during startup | Pre-existing duplicate `stock_on_hand` rows detected | Reconcile duplicate inventory rows before restarting (migration refuses to silently delete or merge stock) |
| `.esproj` fails to load in Visual Studio | Missing JavaScript/TypeScript / Node.js workload | Open Visual Studio Installer → Modify Visual Studio 2026 → install **Node.js development** (or **ASP.NET and web development** with JavaScript/TypeScript support) |

---

## 7. Verification Status, Known Interactive Finding & Pending IDE Validation

**Technical Tooling Baseline:** `ea413f9c5b5fa7d76f2721c642d98642d366b127` (GitHub Actions Workflow `#447`, Run `48728378102`, Attempt `1`, 3/3 jobs passed; `VS-F01`/`VS-F01-R01`, `VS-F02`/`VS-F02-R01`, and `VS-F03` verified). **Unconditional Visual Studio GUI acceptance is not claimed** pending resolution and interactive UAT of `VS-F04-R01` below.

- **Observed Interactive Tooling Defect (`VS-F04-R01 — Shared Startup Profile Registration`):**
  - During interactive Visual Studio 2026 testing, `Nexus 3PL — Full Stack` and `Nexus 3PL — Backend Only` did not appear in the Visual Studio startup dropdown because the committed `Warehouse3PL.slnLaunch` wrapped profiles inside `{ "Version": "1.0", "Profiles": [...] }`, whereas Visual Studio 2026 expects a **top-level JSON array** (`[ { "Name": "...", "Projects": [...] } ]`, as confirmed in Visual Studio-generated `Warehouse3PL.slnLaunch.user`).
  - **Required Separate Correction:** Update `Warehouse3PL.slnLaunch` to the top-level JSON array format in a dedicated tooling fix, then complete interactive Visual Studio 2026 UAT (dropdown visibility, `F5`/`Ctrl+F5`, browser launch, login, C# breakpoints, React HMR, Stop/Restart, and Backend-Only Swagger).

- **Directly Verified (Automated & Local Execution on Windows):**
  - `dotnet build Warehouse3PL.slnx` and Visual Studio 2026 `MSBuild 18.11.1` build (including `Nexus3PLFrontend.esproj`).
  - Idempotent `scripts/dev/bootstrap-local-stack.ps1` execution (cold start + repeat run with zero data loss).
  - Direct Windows execution of `npm run dev:vs` (`scripts/dev/start-frontend.mjs` via `process.execPath` -> `vite.js`): two full startup → HTTP `200` on `http://127.0.0.1:3001/login` → clean shutdown (port `3001` free, zero orphan processes) cycles, plus live port `3001` conflict detection reporting `node (PID ...)` with exit code `1`.
  - Authoritative `StartupReadinessState` (`503` vs `200 {"status":"ready"}`) and `VsDevBootstrapGuard` unit tests (`VsDevBootstrapGuardTests`), plus strict readiness payload validation (`401`/`403`/`404`/`503`/malformed JSON) and resumable polling recovery tests (`login-readiness.test.tsx`).
  - Live Full Stack launch (`:5000` Swagger + `/api/v1/health/ready`, `:3001` Vite `/login`, proxied JWT login & `/api/v1/facilities`).
- **Pending Manual Interactive Visual Studio 2026 GUI Verification:**
  - Opening `Warehouse3PL.slnx` interactively in `devenv.exe`, selecting `Nexus 3PL — Full Stack` / `Nexus 3PL — Backend Only`, pressing `F5` and `Ctrl+F5`, observing automatic browser launch, hitting C# breakpoints under the VS debugger, editing a `.tsx` file to observe live React HMR, and using IDE Stop (`Shift+F5`) / Restart (`Ctrl+Shift+F5`).
