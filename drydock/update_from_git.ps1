# DryDock - Copyright (c) 2026 uboatsalamander
# SPDX-License-Identifier: CC-BY-NC-SA-4.0
# https://creativecommons.org/licenses/by-nc-sa/4.0/
param([switch]$build, [switch]$no_pause)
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
Write-Host ' DryDock | Update from Git' -ForegroundColor Cyan
Write-Host '========================================' -ForegroundColor Cyan
try {
    $step = '1/3 Initializing Git'
    Show-Step $step
    & (Join-Path $PSScriptRoot 'initialize_git.ps1') -no_pause
    function Invoke-Git {
        & git.exe -C $root @args
        if ($LASTEXITCODE -ne 0) { throw "Git failed: $args" }
    }
    $root = Split-Path $PSScriptRoot -Parent
    $url = 'https://github.com/uboatsalamander/drydock.git'
    Get-Command git.exe -ErrorAction Stop | Out-Null
    $step = '2/3 Synchronizing repository'
    Show-Step $step
    Show-Info 'Synchronizing DryDock with GitHub...'
    Show-Warn 'Local changes to tracked files will be overwritten.'
    Invoke-Git reset --hard origin/main
    Show-Ok "Current commit: $(Invoke-Git rev-parse HEAD)"
    $step = '3/3 Building DryDock'
    Show-Step $step
    if ($build) { & (Join-Path $PSScriptRoot 'build.ps1') -no_pause } else { Show-Skip 'Build not requested.' }

    if (!$no_pause) {
        Write-Host ""
        Show-Ok ("Update from Git completed successfully in {0:N1}s." -f $timer.Elapsed.TotalSeconds)
    }
} catch {
    $detail = "update_from_git.ps1 / ${step}: $($_.Exception.Message)"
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
