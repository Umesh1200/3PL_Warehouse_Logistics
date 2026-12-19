[CmdletBinding()]
param(
    [switch]$SkipMigrate,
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

function Test-TcpReachable([string]$hostName, [int]$port, [int]$timeoutMs = 800) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $async = $client.BeginConnect($hostName, $port, $null, $null)
        if ($async.AsyncWaitHandle.WaitOne($timeoutMs, $false) -and $client.Connected) {
            $client.EndConnect($async)
            return $true
        }
        return $false
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

# 1. Check for port conflict on 5000 (API).
#    Port 3001 (Vite frontend) is checked race-free right before Vite binds in scripts/dev/start-frontend.mjs.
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

# 2. Prefer already-running local PostgreSQL (127.0.0.1:5432) and Redis (127.0.0.1:6379) so Docker remains optional.
$localPgUp = Test-TcpReachable -hostName "127.0.0.1" -port 5432
$localRedisUp = Test-TcpReachable -hostName "127.0.0.1" -port 6379

if ($localPgUp -and $localRedisUp) {
    Write-Step "Detected locally running PostgreSQL (127.0.0.1:5432) and Redis (127.0.0.1:6379); Docker is not required."
}
else {
    Write-Step "Local PostgreSQL/Redis not both listening (PG: $localPgUp, Redis: $localRedisUp). Falling back to Docker Compose..."
    if (-not (Test-Path $composeFile)) {
        Fail-Bootstrap "docker-compose.yml not found at '$composeFile' and local PostgreSQL/Redis are not both running." "Start local PostgreSQL (5432) and Redis (6379), or restore docker-compose.yml."
    }

    Write-Step "Checking Docker Desktop availability..."
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        Fail-Bootstrap "Docker CLI ('docker') is not installed and local PostgreSQL/Redis are not both running." "Either install & start local PostgreSQL (5432) + Redis (6379), or install Docker Desktop and restart Visual Studio."
    }

    $dockerInfo = & docker info --format "{{.ServerVersion}}" 2>&1
    if ($LASTEXITCODE -ne 0) {
        Fail-Bootstrap "Docker Desktop is not running and local PostgreSQL/Redis are not both listening ($dockerInfo)." "Either start local PostgreSQL (5432) + Redis (6379), OR start Docker Desktop and press F5 again."
    }
    Write-Step "Docker Desktop is running (Engine $dockerInfo)."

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
}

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
