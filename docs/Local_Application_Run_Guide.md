# Local Application Run Guide — Nexus 3PL Warehouse & Logistics

This guide provides verified instructions for running the complete 3PL Warehouse & Logistics web application locally (PostgreSQL 16, Redis 7, ASP.NET Core WebApi, and React/Vite frontend) without requiring any external government (IRD CBMS, VCTS, NRB) or commercial courier credentials.

All commands, ports, URLs, and default development accounts below are verified directly against the repository configuration (`docker-compose.yml`, `src/Presentation/Warehouse3PL.WebApi/appsettings.json`, `launchSettings.json`, `Program.cs`, `DbInitializer.cs`, and `src/UI/Nexus3PLFrontend/vite.config.ts`).

---

## 1. Required Development Software

- **.NET SDK 10.0** (`dotnet --version`)
- **Node.js 20+** and **npm** (`node --version`, `npm --version`)
- **Docker Desktop** (or Docker Engine with `docker compose`) for PostgreSQL 16 and Redis 7
- **Git**

---

## 2. Start PostgreSQL 16 and Redis 7

From the repository root (`C:\Code\3PL_Warehouse_Logistics`):

```bash
docker compose up -d postgres redis
```

> **Note:** `docker-compose.yml` also defines an optional `keycloak` service on port `8080`, which is **disabled by default** (`Jwt:UseKeycloak = false` in `appsettings.json`). You only need `postgres` and `redis` for local operation.

Verify both containers are healthy:

```bash
docker compose ps
```

Verified `docker-compose.yml` service parameters:
- **PostgreSQL 16:** `localhost:5432`, Database `warehouse3pl_db`, Username `postgres`, Password **`postgrespassword`**
- **Redis 7:** `localhost:6379`

---

## 3. Configure & Apply Backend Database Migrations

> **Important Password Note:** `appsettings.json` defaults to `Password=postgres`, whereas `docker-compose.yml` sets `POSTGRES_PASSWORD=postgrespassword`. Pass the matching connection string via environment variable (or User Secrets) when running locally against `docker-compose.yml`.

### PowerShell (Windows)

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ConnectionStrings__DefaultConnection = "Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword"
$env:Redis__EnableRedis = "true"
$env:Redis__ConnectionString = "127.0.0.1:6379,abortConnect=false"
$env:Cors__AllowedOrigins__0 = "http://127.0.0.1:3001"
$env:Cors__AllowedOrigins__1 = "http://localhost:3001"
```

### Bash (Linux / macOS)

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__DefaultConnection="Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword"
export Redis__EnableRedis=true
export Redis__ConnectionString="127.0.0.1:6379,abortConnect=false"
export Cors__AllowedOrigins__0="http://127.0.0.1:3001"
export Cors__AllowedOrigins__1="http://localhost:3001"
```

### Apply EF Core Migrations (Safe Pre-Flight Upgrade)

```bash
dotnet run --project src/Presentation/Warehouse3PL.WebApi/Warehouse3PL.WebApi.csproj -- --migrate-db
```

---

## 4. Start the Backend API

In the same terminal (with the environment variables above set):

```bash
dotnet run --project src/Presentation/Warehouse3PL.WebApi/Warehouse3PL.WebApi.csproj --launch-profile http
```

Verified Backend URLs (`launchSettings.json` & `Program.cs`):
- **Backend API Base URL:** `http://localhost:5000` (or `http://127.0.0.1:5000`)
- **Swagger UI (enabled in `Development`, served at root):** `http://localhost:5000/`
- **OpenAPI JSON:** `http://localhost:5000/swagger/v1/swagger.json`

On first startup in `Development`, `DbInitializer.SeedAsync()` automatically seeds reference countries (`US`, `NP`, etc.), currencies (`USD`, `NPR`, etc.), roles/permissions, `FAC-ORD1` (Chicago US Hub), `APEX-001` (Apex Retail client), and safe development accounts.

---

## 5. Start the Frontend Application

Open a second terminal and navigate to `src/UI/Nexus3PLFrontend`:

```bash
cd src/UI/Nexus3PLFrontend
npm ci
npm run dev
```

Verified Frontend URL (`vite.config.ts`):
- **Local Website URL:** **`http://127.0.0.1:3001`**
- Vite automatically proxies all `/api/*` requests from `http://127.0.0.1:3001/api/...` to `http://127.0.0.1:5000/api/...`, avoiding CORS issues during local development.

---

## 6. Safe Development Accounts

Seeded by `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Seed/DbInitializer.cs` for local development only:

| Role / UserType | Email | Password | Intended Use |
| :--- | :--- | :--- | :--- |
| **SuperAdmin (`Staff`)** | `admin@3pllogistics.com` | `Admin123!` | Full warehouse, master-data, multi-country, billing, fleet, and integration hub administration |
| **ClientAdmin (`Client` — Apex Retail)** | `client.admin@apexretail.com` | `Client123!` | Demonstrating tenant-scoped client portal access and RBAC boundaries |

> **Security Reminder:** Never use these seeded development credentials in staging or production environments. All external production integration gates (`ExternalConnectors:EnableLive*`) are **disabled (`false`) by default**.

---

## 7. Recommended Demonstration Data & Example Operational Workflow

After signing in at `http://127.0.0.1:3001/login` as `admin@3pllogistics.com`:

1. **Explore Multi-Country Master Data:**
   - Open **Global & Platform → Countries** (`/app/admin/countries`) and **Currencies** (`/app/admin/currencies`) to inspect `NP` (`NPR`, `Asia/Kathmandu`) and `US` (`USD`, `America/Chicago`).
   - Open **Warehouse Master → Facilities** (`/app/admin/facilities`) to inspect `FAC-ORD1` (US) or create a Nepal facility (`countryCode = NP`, `timezone = Asia/Kathmandu`, `defaultCurrencyCode = NPR`).
2. **Inbound Receiving & Putaway:**
   - Create a receiving session under **Operational Workflows → Inbound & Receiving** (`/app/inbound/receiving`), receive units, and complete the session.
   - Execute directed putaway under **Directed Putaway** (`/app/inbound/putaway`) and verify available stock under **Inventory Balances** (`/app/inventory/stock`).
3. **Outbound Order → Pick → Pack → Shipment & BOL:**
   - Create and allocate an order under **Outbound Orders** (`/app/outbound/orders`).
   - Generate and release a wave under **Pick Waves** (`/app/outbound/waves`), pick into a tote under **Directed Picking** (`/app/outbound/picking`), pack and generate a simulated shipping label under **Packing & Cartonization** (`/app/outbound/packing`), and consolidate + issue BOL under **Shipment Consolidation** (`/app/outbound/shipping`).
4. **Fleet, Conditional VCTS & Dispatch:**
   - Configure drivers, vehicles, and dispatch policies under **Global & Platform → Fleet & Dispatch Policies** (`/app/admin/fleet`).
   - Assign fleet, evaluate conditional Nepal VCTS readiness (for `NP` facilities; automatically not applicable for `US`), dispatch, and generate a revocable public tracking share (`/track/<token>`) under **Transportation & Carriers** (`/app/transportation/dispatch`).
5. **Commercial Billing, Taxation & CBMS Readiness:**
   - Open **Billing & Invoicing** (`/app/billing`) to configure a Rate Card (`USD` or `NPR`), run a Billing Period, issue an invoice (with 13% VAT + CBMS readiness for `NP` legal entities), and record payment.
6. **Verify Client RBAC Boundary:**
   - Sign out and sign back in as `client.admin@apexretail.com` (`Client123!`) to observe restricted client navigation and tenant-scoped inventory/orders/billing views.

---

## 8. Troubleshooting Common Startup Issues

| Symptom | Cause | Resolution |
| :--- | :--- | :--- |
| `28P01: password authentication failed for user "postgres"` | `appsettings.json` uses `Password=postgres` while `docker-compose.yml` uses `postgrespassword` | Set `ConnectionStrings__DefaultConnection` with `Password=postgrespassword` as shown in Section 3 |
| `Port 3001 is already in use` | `vite.config.ts` sets `strictPort: true` on `3001` | Stop the existing process using port `3001` before running `npm run dev` |
| Frontend `/api/*` returns `502` / `ECONNREFUSED` | Backend API is not running on `http://127.0.0.1:5000` | Start `Warehouse3PL.WebApi` with `--launch-profile http` and verify `http://localhost:5000/` loads Swagger |
| `RedisConnectionException` on startup | `Redis__EnableRedis=true` set while Redis container is stopped | Run `docker compose up -d redis` or set `Redis__EnableRedis=false` |
| `TD-01 migration aborted` during `--migrate-db` | Pre-existing duplicate `stock_on_hand` rows detected | Reconcile duplicate inventory rows before re-running `--migrate-db` (migration intentionally refuses to delete or merge stock) |
