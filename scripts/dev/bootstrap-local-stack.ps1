[CmdletBinding()]
param(
    [switch]$SkipMigrate,
    [switch]$CheckFrontendPort,
    [int]$ReadyTimeoutSeconds = 60
)

$ErrorActionPreference = 'Stop'

function Write-Step([string]$msg) {
    Write-Host "[Nexus 3PL Dev Bootstrap] $msg" -ForegroundColor Cyan
}

function Fail-Bootstrap([string]$reason, [string]$action) {
    Write-Host ""
    Write-Host "================================================================================" -ForegroundColor Red
    Write-Host "[Nexus 3PL Dev Bootstrap] STARTUP FAILED: $reason" -ForegroundColor Red
    Write-Host "[Nexus 3PL Dev Bootstrap] Action required: $action" -ForegroundColor Yellow
    Write-Host "================================================================================" -ForegroundColor Red
    exit 1
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$composeFile = Join-Path $repoRoot "docker-compose.yml"
if (-not (Test-Path $composeFile)) {
    Fail-Bootstrap "docker-compose.yml not found at '$composeFile'." "Run this script from the 3PL_Warehouse_Logistics repository."
}

# 1. Verify Docker CLI & Docker Desktop daemon
Write-Step "Checking Docker Desktop availability..."
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    Fail-Bootstrap "Docker CLI ('docker') is not installed or not on PATH." "Install Docker Desktop and restart Visual Studio."
}

$dockerInfo = & docker info --format "{{.ServerVersion}}" 2>&1
if ($LASTEXITCODE -ne 0) {
    Fail-Bootstrap "Docker Desktop is not running or unreachable ($dockerInfo)." "Start Docker Desktop, wait until the engine is running, and press F5 again."
}
Write-Step "Docker Desktop is running (Engine $dockerInfo)."

# 2. Check for port conflicts on 5000 (API) and optionally 3001 (Vite frontend)
function Test-PortInUse([int]$port, [string]$serviceName) {
    $listeners = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
    if ($listeners) {
        $pids = ($listeners | Select-Object -ExpandProperty OwningProcess -Unique)
        $procInfo = ($pids | ForEach-Object {
            $p = Get-Process -Id $_ -ErrorAction SilentlyContinue
            if ($p) { "$($p.ProcessName) (PID $_)" } else { "PID $_" }
        }) -join ", "
        Fail-Bootstrap "Port $port required by $serviceName is already in use by: $procInfo." "Stop the conflicting process or previous debug session and press F5 again."
    }
}

Test-PortInUse -port 5000 -serviceName "ASP.NET Core WebApi"
if ($CheckFrontendPort) {
    Test-PortInUse -port 3001 -serviceName "Vite Frontend Dev Server"
}

# 3. Start PostgreSQL 16 and Redis 7 idempotently via Docker Compose
Write-Step "Ensuring PostgreSQL 16 and Redis 7 containers are running (docker compose up -d postgres redis)..."
Push-Location $repoRoot
try {
    & docker compose -f $composeFile up -d postgres redis
    if ($LASTEXITCODE -ne 0) {
        Fail-Bootstrap "docker compose up -d postgres redis failed with exit code $LASTEXITCODE." "Inspect Docker Desktop logs or port conflicts on 5432 / 6379."
    }
}
finally {
    Pop-Location
}

# 4. Wait for PostgreSQL 16 readiness
Write-Step "Waiting for PostgreSQL 16 readiness (warehouse3pl_postgres)..."
$deadline = (Get-Date).AddSeconds($ReadyTimeoutSeconds)
$pgReady = $false
while ((Get-Date) -lt $deadline) {
    $pgOut = & docker exec warehouse3pl_postgres pg_isready -U postgres -d warehouse3pl_db 2>&1
    if ($LASTEXITCODE -eq 0) {
        $pgReady = $true
        break
    }
    Start-Sleep -Seconds 1
}
if (-not $pgReady) {
    Fail-Bootstrap "PostgreSQL 16 did not become ready within ${ReadyTimeoutSeconds}s." "Check 'docker logs warehouse3pl_postgres' and ensure port 5432 is not blocked."
}
Write-Step "PostgreSQL 16 is ready."

# 5. Wait for Redis 7 readiness
Write-Step "Waiting for Redis 7 readiness (warehouse3pl_redis)..."
$redisReady = $false
while ((Get-Date) -lt $deadline) {
    $redisOut = & docker exec warehouse3pl_redis redis-cli ping 2>&1
    if ($LASTEXITCODE -eq 0 -and ($redisOut -match "PONG")) {
        $redisReady = $true
        break
    }
    Start-Sleep -Seconds 1
}
if (-not $redisReady) {
    Fail-Bootstrap "Redis 7 did not respond with PONG within ${ReadyTimeoutSeconds}s." "Check 'docker logs warehouse3pl_redis' and ensure port 6379 is not blocked."
}
Write-Step "Redis 7 is ready."

# 6. Optionally apply pending EF Core migrations via supported --migrate-db entry point (when run standalone)
if (-not $SkipMigrate) {
    Write-Step "Applying pending EF Core migrations via --migrate-db..."
    $connStr = $env:ConnectionStrings__DefaultConnection
    if ([string]::IsNullOrWhiteSpace($connStr)) {
        $connStr = "Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword"
    }
    $env:ConnectionStrings__DefaultConnection = $connStr
    $env:ASPNETCORE_ENVIRONMENT = "Development"
    $webApiProj = Join-Path $repoRoot "src\Presentation\Warehouse3PL.WebApi\Warehouse3PL.WebApi.csproj"
    & dotnet run --project $webApiProj --no-launch-profile -- --migrate-db --connection $connStr
    if ($LASTEXITCODE -ne 0) {
        Fail-Bootstrap "EF Core migration (--migrate-db) failed with exit code $LASTEXITCODE." "Review the migration error output above; no inventory or business data was deleted."
    }
    Write-Step "Database migrations are up to date."
}

Write-Step "Local development infrastructure is ready."
exit 0
