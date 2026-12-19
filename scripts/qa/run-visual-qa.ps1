[CmdletBinding()]
param(
    [switch]$Smoke,
    [switch]$Full,
    [switch]$Desktop,
    [switch]$Mobile,
    [switch]$Accessibility,
    [switch]$Record,
    [switch]$Report,
    [switch]$SelfTest,
    [ValidateSet('audit', 'strict')]
    [string]$Mode = 'audit',
    [string]$RunId = ("qa-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$frontendDir = Join-Path $repoRoot "src\UI\Nexus3PLFrontend"

if ($Report) {
    $latest = Get-ChildItem -Path (Join-Path $frontendDir "visual-qa-results") -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $latest) { Write-Error "No visual-qa-results found yet."; exit 1 }
    $reportFile = Join-Path $latest.FullName "report.html"
    Write-Host "Report: $reportFile"
    Start-Process $reportFile
    exit 0
}

$env:VISUAL_QA_RUN_ID = $RunId
$env:VISUAL_QA_MODE = $Mode

Push-Location $frontendDir
try {
    if ($SelfTest) {
        npx playwright test -c playwright.visual.config.ts --project=visual-selftest
        exit $LASTEXITCODE
    }

    if ($Smoke) {
        $env:VISUAL_QA_SCOPE = 'smoke'
        $env:VISUAL_QA_VIEWPORTS = 'smoke'
    }
    elseif ($Full) {
        $env:VISUAL_QA_SCOPE = 'full'
        $env:VISUAL_QA_VIEWPORTS = 'all'
    }
    elseif ($Desktop) {
        $env:VISUAL_QA_SCOPE = 'pilot'
        $env:VISUAL_QA_VIEWPORTS = 'desktop'
    }
    elseif ($Mobile) {
        $env:VISUAL_QA_SCOPE = 'pilot'
        $env:VISUAL_QA_VIEWPORTS = 'mobile'
    }
    else {
        $env:VISUAL_QA_SCOPE = 'pilot'
        $env:VISUAL_QA_VIEWPORTS = 'all'
    }

    if ($Accessibility) { $env:VISUAL_QA_A11Y = 'true' }
    if ($Record) { $env:VISUAL_QA_VIDEO_MODE = 'on' }

    npx playwright test -c playwright.visual.config.ts --project=visual-pilot
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
