[CmdletBinding()]
param(
    [switch]$SkipMigrate,
    [int]$ReadyTimeoutSeconds = 60,
    [ValidateSet('Auto', 'Local', 'Docker')]
    [string]$Mode = 'Auto'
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

function Test-RedisPing([string]$hostName, [int]$port, [int]$timeoutMs = 1500) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $client.ReceiveTimeout = $timeoutMs
        $client.SendTimeout = $timeoutMs
        $async = $client.BeginConnect($hostName, $port, $null, $null)
        if (-not ($async.AsyncWaitHandle.WaitOne($timeoutMs, $false) -and $client.Connected)) {
            return "UNREACHABLE"
        }
        $client.EndConnect($async)
        $stream = $client.GetStream()
        $payload = [System.Text.Encoding]::ASCII.GetBytes("*1`r`n`$4`r`nPING`r`n")
        $stream.Write($payload, 0, $payload.Length)
        $buffer = New-Object byte[] 128
        $read = $stream.Read($buffer, 0, $buffer.Length)
        if ($read -le 0) {
            return "EMPTY"
        }
        $response = [System.Text.Encoding]::ASCII.GetString($buffer, 0, $read).Trim()
        if ($response -like "+PONG*") { return "PONG" }
        if ($response -like "-NOAUTH*") { return "NOAUTH" }
        return "UNEXPECTED:$response"
    }
    catch {
        return "ERROR:$($_.Exception.Message)"
    }
    finally {
        $client.Dispose()
    }
}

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

function Invoke-NativeQuiet([scriptblock]$command) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $command 2>&1 | ForEach-Object { "$_" }
        return @{
            ExitCode = $LASTEXITCODE
            Output   = ($output -join " ").Trim()
        }
    }
    finally {
        $ErrorActionPreference = $prev
    }
}

function Assert-DockerReady {
    if (-not (Test-Path $composeFile)) {
        Fail-Bootstrap "docker-compose.yml not found at '$composeFile'." "Restore docker-compose.yml, or run local PostgreSQL (127.0.0.1:5432) and Redis (127.0.0.1:6379) with -Mode Local."
    }
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        Fail-Bootstrap "Docker CLI ('docker') is not installed or not on PATH." "Either start local PostgreSQL (5432) + Redis (6379), or install Docker Desktop and restart Visual Studio."
    }
    $dockerRes = Invoke-NativeQuiet { docker info --format "{{.ServerVersion}}" }
    if ($dockerRes.ExitCode -ne 0) {
        Fail-Bootstrap "Docker Desktop is not running or unreachable ($($dockerRes.Output))." "Either start local PostgreSQL (5432) + Redis (6379), OR start Docker Desktop and press F5 again."
    }
    Write-Step "Docker Desktop is running (Engine $($dockerRes.Output))."
}

function Get-DockerContainerState([string]$containerName) {
    $res = Invoke-NativeQuiet { docker inspect -f "{{.State.Running}}" $containerName }
    return ($res.ExitCode -eq 0 -and $res.Output -eq "true")
}

function Start-DockerServices([string[]]$services) {
    if ($services.Count -eq 0) { return }
    $svcList = $services -join " "
    Write-Step "Starting Docker Compose service(s): $svcList..."
    Push-Location $repoRoot
    try {
        & docker compose -f $composeFile up -d @services
        if ($LASTEXITCODE -ne 0) {
            Fail-Bootstrap "docker compose up -d $svcList failed with exit code $LASTEXITCODE." "Inspect Docker Desktop logs or resolve port conflicts on 5432 / 6379."
        }
    }
    finally {
        Pop-Location
    }
}

function Wait-DockerPostgresReady([int]$timeoutSeconds) {
    Write-Step "Waiting for PostgreSQL 16 readiness (warehouse3pl_postgres)..."
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $pgRes = Invoke-NativeQuiet { docker exec warehouse3pl_postgres pg_isready -U postgres -d warehouse3pl_db }
        if ($pgRes.ExitCode -eq 0) {
            Write-Step "PostgreSQL 16 (Docker) is ready."
            return
        }
        Start-Sleep -Seconds 1
    }
    Fail-Bootstrap "PostgreSQL 16 did not become ready within ${timeoutSeconds}s." "Check 'docker logs warehouse3pl_postgres' and ensure port 5432 is not blocked."
}

function Wait-DockerRedisReady([int]$timeoutSeconds) {
    Write-Step "Waiting for Redis 7 readiness (warehouse3pl_redis)..."
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $redisRes = Invoke-NativeQuiet { docker exec warehouse3pl_redis redis-cli ping }
        if ($redisRes.ExitCode -eq 0 -and ($redisRes.Output -match "PONG")) {
            Write-Step "Redis 7 (Docker) is ready."
            return
        }
        Start-Sleep -Seconds 1
    }
    Fail-Bootstrap "Redis 7 did not respond with PONG within ${timeoutSeconds}s." "Check 'docker logs warehouse3pl_redis' and ensure port 6379 is not blocked."
}

function Verify-LocalRedisReady([int]$port = 6379) {
    $ping = Test-RedisPing -hostName "127.0.0.1" -port $port
    if ($ping -eq "PONG") {
        Write-Step "Local Redis (127.0.0.1:$port) responded with PONG."
        return
    }
    if ($ping -eq "NOAUTH") {
        Write-Step "Local Redis (127.0.0.1:$port) is reachable and requires authentication (NOAUTH)."
        return
    }
    Fail-Bootstrap "Port $port is listening on 127.0.0.1, but Redis PING failed ($ping)." "Stop the conflicting process on port $port or configure a healthy Redis 7 instance."
}

function Verify-LocalPostgresReachable([int]$port = 5432) {
    if (-not (Test-TcpReachable -hostName "127.0.0.1" -port $port -timeoutMs 1500)) {
        Fail-Bootstrap "Local PostgreSQL (127.0.0.1:$port) is not reachable." "Start PostgreSQL 16 on port $port or run with -Mode Docker."
    }
    Write-Step "Local PostgreSQL TCP endpoint (127.0.0.1:$port) is reachable."
}

# 1. Check for port conflict on 5000 (API).
#    Port 3001 (Vite frontend) is checked race-free right before Vite binds in scripts/dev/start-frontend.mjs.
Test-PortInUse -port 5000 -serviceName "ASP.NET Core WebApi"

# 2. Resolve dependency mode without causing mixed local/Docker port conflicts.
$pgPort = 5432
$redisPort = 6379
$localPgUp = Test-TcpReachable -hostName "127.0.0.1" -port $pgPort
$localRedisUp = Test-TcpReachable -hostName "127.0.0.1" -port $redisPort

Write-Step "Dependency probe (Mode=$Mode): PostgreSQL(${pgPort})=$localPgUp, Redis(${redisPort})=$localRedisUp."

$useDockerPg = $false
$useDockerRedis = $false

if ($Mode -eq 'Local') {
    if (-not $localPgUp -or -not $localRedisUp) {
        Fail-Bootstrap "Mode 'Local' requested, but dependencies are not both listening (PG: $localPgUp, Redis: $localRedisUp)." "Start local PostgreSQL ($pgPort) and Redis ($redisPort), or run with -Mode Auto / -Mode Docker."
    }
    Verify-LocalPostgresReachable -port $pgPort
    Verify-LocalRedisReady -port $redisPort
    Write-Step "Using local PostgreSQL and Redis (Docker not required)."
}
elseif ($Mode -eq 'Docker') {
    Assert-DockerReady
    $dockerPgRunning = Get-DockerContainerState "warehouse3pl_postgres"
    $dockerRedisRunning = Get-DockerContainerState "warehouse3pl_redis"
    if ($localPgUp -and -not $dockerPgRunning) {
        Fail-Bootstrap "Mode 'Docker' requested, but port $pgPort is already bound by a non-Docker process." "Stop the local PostgreSQL service on port $pgPort, or run with -Mode Auto."
    }
    if ($localRedisUp -and -not $dockerRedisRunning) {
        Fail-Bootstrap "Mode 'Docker' requested, but port $redisPort is already bound by a non-Docker process." "Stop the local Redis service on port $redisPort, or run with -Mode Auto."
    }
    Start-DockerServices -services @("postgres", "redis")
    $useDockerPg = $true
    $useDockerRedis = $true
}
else {
    # Auto mode: supports (a) both local, (b) both Docker, and (c) mixed local+Docker without port conflicts.
    if ($localPgUp -and $localRedisUp) {
        Verify-LocalPostgresReachable -port $pgPort
        Verify-LocalRedisReady -port $redisPort
        Write-Step "Detected healthy local PostgreSQL and Redis; Docker is not required."
    }
    else {
        Assert-DockerReady
        $servicesToStart = @()

        if (-not $localPgUp) {
            $servicesToStart += "postgres"
            $useDockerPg = $true
        }
        else {
            if (Get-DockerContainerState "warehouse3pl_postgres") {
                Write-Step "PostgreSQL ($pgPort) is already served by container 'warehouse3pl_postgres'."
                $useDockerPg = $true
            }
            else {
                Write-Step "Mixed mode: using existing local PostgreSQL on 127.0.0.1:$pgPort (skipping Docker 'postgres' to avoid port conflict)."
                Verify-LocalPostgresReachable -port $pgPort
            }
        }

        if (-not $localRedisUp) {
            $servicesToStart += "redis"
            $useDockerRedis = $true
        }
        else {
            if (Get-DockerContainerState "warehouse3pl_redis") {
                Write-Step "Redis ($redisPort) is already served by container 'warehouse3pl_redis'."
                $useDockerRedis = $true
            }
            else {
                Write-Step "Mixed mode: using existing local Redis on 127.0.0.1:$redisPort (skipping Docker 'redis' to avoid port conflict)."
                Verify-LocalRedisReady -port $redisPort
            }
        }

        Start-DockerServices -services $servicesToStart
    }
}

# 3. Wait for any Docker-managed dependency readiness.
if ($useDockerPg) {
    Wait-DockerPostgresReady -timeoutSeconds $ReadyTimeoutSeconds
}
if ($useDockerRedis) {
    Wait-DockerRedisReady -timeoutSeconds $ReadyTimeoutSeconds
}

# 4. Verify actual host-side PostgreSQL authentication, target database existence, and SELECT 1.
#    (A TCP check or container loopback pg_isready alone never verifies host password auth.)
$webApiProj = Join-Path $repoRoot "src\Presentation\Warehouse3PL.WebApi\Warehouse3PL.WebApi.csproj"
$webApiDir = Split-Path $webApiProj -Parent
$webApiDll = Join-Path $webApiDir "bin\Debug\net10.0\Warehouse3PL.WebApi.dll"

if ([string]::IsNullOrWhiteSpace($env:ASPNETCORE_ENVIRONMENT)) {
    $env:ASPNETCORE_ENVIRONMENT = "Development"
}

Write-Step "Verifying actual PostgreSQL authentication and SELECT 1 via host driver..."
if (Test-Path $webApiDll) {
    $checkRes = Invoke-NativeQuiet { dotnet $webApiDll --check-db --contentRoot $webApiDir }
}
else {
    $checkRes = Invoke-NativeQuiet { dotnet run --project $webApiProj --no-launch-profile -- --check-db }
}

if ($checkRes.ExitCode -eq 10) {
    Fail-Bootstrap "PostgreSQL authentication failed (SQLSTATE 28P01)." "Verify ConnectionStrings:DefaultConnection matches the running PostgreSQL instance (set via 'dotnet user-secrets set ConnectionStrings:DefaultConnection ... --project src/Presentation/Warehouse3PL.WebApi', env var, or launch profile). Do NOT reset existing volumes."
}
elseif ($checkRes.ExitCode -eq 11) {
    Fail-Bootstrap "Target PostgreSQL database does not exist (SQLSTATE 3D000)." "Check the Database name in ConnectionStrings:DefaultConnection and ensure the existing Docker/local database is present."
}
elseif ($checkRes.ExitCode -ne 0) {
    Fail-Bootstrap "PostgreSQL authenticated readiness check failed (exit $($checkRes.ExitCode)): $($checkRes.Output)" "Verify PostgreSQL is accepting TCP connections on the configured host/port and credentials are valid."
}
Write-Step "$($checkRes.Output)"

# 5. Optionally apply pending EF Core migrations via supported --migrate-db entry point (using env var, not CLI secret args)
if (-not $SkipMigrate) {
    Write-Step "Applying pending EF Core migrations via --migrate-db..."
    if (Test-Path $webApiDll) {
        & dotnet $webApiDll --migrate-db --contentRoot $webApiDir
    }
    else {
        & dotnet run --project $webApiProj --no-launch-profile -- --migrate-db
    }
    if ($LASTEXITCODE -ne 0) {
        Fail-Bootstrap "EF Core migration (--migrate-db) failed with exit code $LASTEXITCODE." "Review the migration error output above; no inventory or business data was deleted."
    }
    Write-Step "Database migrations are up to date."
}

Write-Step "Local development infrastructure is ready."
exit 0
