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
Write-Host ' DryDock | Initialize Git' -ForegroundColor Cyan
Write-Host '========================================' -ForegroundColor Cyan
try {
    function Invoke-Git {
        & git.exe -C $root @args
        if ($LASTEXITCODE -ne 0) { throw "Git failed: $args" }
    }
    $step = '1/4 Checking repository'
    Show-Step $step
    $root = Split-Path $PSScriptRoot -Parent
    $url = 'https://github.com/uboatsalamander/drydock.git'
    Get-Command git.exe -ErrorAction Stop | Out-Null
    Show-Ok 'Git is available.'
    if (Test-Path (Join-Path $PSScriptRoot '.git')) { throw 'Nested legacy repository detected. Use a fresh installation.' }
    if (!(Test-Path (Join-Path $root '.git'))) {
        Invoke-Git init -b main
        Show-Ok 'Repository initialized.'
    } else { Show-Skip 'Repository already initialized.' }
    $actual = Invoke-Git rev-parse --show-toplevel
    if ([IO.Path]::GetFullPath($actual) -ne [IO.Path]::GetFullPath($root)) { throw 'Unexpected Git root.' }
    $branch = Invoke-Git symbolic-ref --short HEAD
    if ($branch -ne 'main') { throw 'Expected main branch.' }
    $step = '2/4 Configuring remote and protection'
    Show-Step $step
    $remotes = @(Invoke-Git remote)
    if ($remotes -notcontains 'origin') { Invoke-Git remote add origin $url }
    if ((Invoke-Git remote get-url origin) -ne $url) { throw 'Unexpected origin URL.' }
    Show-Ok 'Remote origin verified.'
    $existing = & git.exe -C $root config --get core.hooksPath
    if ($LASTEXITCODE -eq 0) {
        if ($existing -eq '.githooks') { Show-Warn 'Legacy hooks path detected; updating.' }
        elseif ($existing -ne 'drydock/.githooks') { throw "Unknown hooksPath: $existing. Review manually." }
        else { Show-Skip 'Hooks path already configured.' }
    }
    $defaultHooks = Join-Path $root '.git/hooks'
    foreach ($name in @('pre-commit','pre-push')) {
        if (Test-Path (Join-Path $defaultHooks $name)) { throw 'Existing Git hook found; review manually.' }
        if (!(Test-Path (Join-Path $PSScriptRoot ".githooks/$name"))) { throw 'Publication hook missing.' }
    }
    Invoke-Git config --local core.hooksPath drydock/.githooks
    Show-Ok 'Publication hooks configured.'
    Invoke-Git config --local core.autocrlf false
    $step = '3/4 Fetching repository history'
    Show-Step $step
    Invoke-Git fetch origin main
    & git.exe -C $root rev-parse --verify --quiet HEAD | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Show-Info 'Attaching repository history...'
        # Attach history without overwriting existing ZIP files.
        Invoke-Git reset --mixed origin/main
    }
    Invoke-Git branch --set-upstream-to=origin/main main
    Show-Ok 'Upstream configured.'
    $step = '4/4 Preparing runtime directories'
    Show-Step $step
    foreach ($dir in @('workshop','steamcmd','staging','profiles','exports','logs')) {
        New-Item -ItemType Directory -Force -Path (Join-Path $root $dir) | Out-Null
    }
    Show-Ok 'Git initialized and publication protection enabled.'

    if (!$no_pause) {
        Write-Host ""
        Show-Ok ("Initialize Git completed successfully in {0:N1}s." -f $timer.Elapsed.TotalSeconds)
    }
} catch {
    $detail = "initialize_git.ps1 / ${step}: $($_.Exception.Message)"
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
