# DryDock - Copyright (c) 2026 uboatsalamander
# SPDX-License-Identifier: CC-BY-NC-SA-4.0
# https://creativecommons.org/licenses/by-nc-sa/4.0/
param([switch]$no_pause)
$ErrorActionPreference = 'Stop'
$timer = [Diagnostics.Stopwatch]::StartNew()
$step = 'Starting'
function Show-Step([string]$message) {
    Write-Host ""
    Write-Host "[STEP] $message" -ForegroundColor Cyan
}
function Show-Info([string]$message) { Write-Host "[INFO] $message" -ForegroundColor Gray }
function Show-Ok([string]$message) { Write-Host "[ OK ] $message" -ForegroundColor Green }
function Show-Warn([string]$message) { Write-Host "[WARN] $message" -ForegroundColor Yellow }
function Show-Skip([string]$message) { Write-Host "[SKIP] $message" -ForegroundColor DarkGray }
Write-Host ""
Write-Host '========================================' -ForegroundColor Cyan
Write-Host ' DryDock | Run' -ForegroundColor Cyan
Write-Host '========================================' -ForegroundColor Cyan
try {
    $step = '1/2 Preparing project'
    Show-Step $step
    $generated = Join-Path $PSScriptRoot 'src/obj'
    if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Recurse -Force }
    $step = '2/2 Running DryDock'
    Show-Step $step
    & dotnet run --project (Join-Path $PSScriptRoot 'src/DryDock.csproj')
    if ($LASTEXITCODE -ne 0) { throw "Run failed (exit code $LASTEXITCODE)." }
    Show-Ok 'DryDock exited successfully.'

    if (!$no_pause) {
        Write-Host ""
        Show-Ok ("Run completed successfully in {0:N1}s." -f $timer.Elapsed.TotalSeconds)
    }
} catch {
    $detail = "run.ps1 / ${step}: $($_.Exception.Message)"
    if ($no_pause) { throw $detail }
    Write-Host ""
    Write-Host "[ERROR] $detail" -ForegroundColor Red
    Write-Host ("[ERROR] Operation failed after {0:N1}s." -f $timer.Elapsed.TotalSeconds) -ForegroundColor Red
    if ($env:CI -or $env:GITHUB_ACTIONS -or ![Environment]::UserInteractive -or [Console]::IsInputRedirected) { throw $detail }
    $global:LASTEXITCODE = 1
} finally {
    if (!$no_pause -and [Environment]::UserInteractive -and !$env:CI -and !$env:GITHUB_ACTIONS -and ![Console]::IsInputRedirected) {
        Write-Host ""
        Write-Host 'Press Enter to continue ...' -NoNewline
        [void][Console]::ReadLine()
    }
}
