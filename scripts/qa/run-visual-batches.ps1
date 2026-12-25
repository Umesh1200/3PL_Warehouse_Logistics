[CmdletBinding()]
param(
    [ValidateSet('smoke', 'pilot', 'full')]
    [string]$Scope = 'full',
    [ValidateSet('all', 'desktop', 'mobile', 'smoke')]
    [string]$Viewports = 'all',
    [int]$BatchTotal = 8,
    [string]$RunId = ("batch-" + (Get-Date -Format "yyyyMMdd-HHmmss")),
    [ValidateSet('audit', 'candidate', 'strict')]
    [string]$Mode = 'audit',
    [string]$BaselineDir = '',
    [switch]$Resume,
    [switch]$RetryFailed,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$frontendDir = Join-Path $repoRoot "src\UI\Nexus3PLFrontend"

# P772-C02: -RetryFailed MUST activate resume semantics so batch 0 never wipes completed records.
$effectiveResume = [bool]($Resume -or $RetryFailed)

$env:VISUAL_QA_RUN_ID = $RunId
$env:VISUAL_QA_SCOPE = $Scope
$env:VISUAL_QA_VIEWPORTS = $Viewports
$env:VISUAL_QA_MODE = $Mode
$env:VISUAL_QA_BATCH_TOTAL = "$BatchTotal"
$env:VISUAL_QA_RESUME = $(if ($effectiveResume) { 'true' } else { 'false' })
if ($BaselineDir) { $env:VISUAL_QA_BASELINE_DIR = $BaselineDir }
if ($RetryFailed) { $env:VISUAL_QA_RETRY_FAILED = 'true' } else { $env:VISUAL_QA_RETRY_FAILED = 'false' }
if ($DryRun) { $env:VISUAL_QA_DRY_RUN = 'true' }

$failedBatches = @()
Push-Location $frontendDir
try {
    for ($b = 0; $b -lt $BatchTotal; $b++) {
        Write-Host "[Visual QA Orchestrator] Running batch $($b + 1)/$BatchTotal (RunId=$RunId, Scope=$Scope, Viewports=$Viewports, Resume=$($env:VISUAL_QA_RESUME), RetryFailed=$($env:VISUAL_QA_RETRY_FAILED))..." -ForegroundColor Cyan
        $env:VISUAL_QA_BATCH_INDEX = "$b"
        if ($b -gt 0 -and -not $DryRun) {
            $env:VISUAL_QA_RESUME = 'true'
        }
        npx playwright test -c playwright.visual.config.ts --project=visual-pilot
        if ($LASTEXITCODE -ne 0) {
            $failedBatches += $b
            Write-Host "[Visual QA Orchestrator] Batch $b exited $LASTEXITCODE (continuing remaining batches)." -ForegroundColor Yellow
        }
    }
}
finally {
    Pop-Location
}

$reportPath = Join-Path $frontendDir "visual-qa-results\$RunId\report.html"
if (Test-Path $reportPath) {
    Write-Host "[Visual QA Orchestrator] Consolidated HTML report: $reportPath" -ForegroundColor Green
}

if ($failedBatches.Count -gt 0) {
    Write-Host "[Visual QA Orchestrator] Completed with failed batch indices: $($failedBatches -join ', ')" -ForegroundColor Red
    exit 1
}

Write-Host "[Visual QA Orchestrator] All $BatchTotal batches completed cleanly." -ForegroundColor Green
exit 0
