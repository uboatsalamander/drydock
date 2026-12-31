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
Write-Host ' DryDock | Build' -ForegroundColor Cyan
Write-Host '========================================' -ForegroundColor Cyan
try {
    $step = '1/3 Preparing build'
    Show-Step $step
    Get-Command dotnet -ErrorAction Stop | Out-Null
    Show-Ok '.NET CLI available.'
    $root = Split-Path $PSScriptRoot -Parent
    $project = Join-Path $PSScriptRoot 'src/DryDock.csproj'
    $publish = Join-Path ([IO.Path]::GetTempPath()) ('DryDock-' + [guid]::NewGuid())
    try {
        $generated = Join-Path $PSScriptRoot 'src/obj'
        if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Recurse -Force }
        $step = '2/3 Publishing win-x64 executable'
        Show-Step $step
        & dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o $publish
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
        $exe = Join-Path $publish 'DryDock.exe'
        if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Publish did not produce DryDock.exe.' }
        if (@(Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object FullName -ne $exe).Count -gt 0) { throw 'Unexpected loose publish files.' }
        Show-Ok 'Single-file publish validated.'
        $step = '3/3 Deploying executable'
        Show-Step $step
        $target = Join-Path $root 'DryDock.exe'
        $temp = Join-Path $root ('DryDock-' + [guid]::NewGuid() + '.exe')
        $backup = "$temp.bak"
        try {
            Copy-Item -LiteralPath $exe -Destination $temp
            if (Test-Path -LiteralPath $target) {
                Show-Info 'Replacing existing executable...'
                [IO.File]::Replace($temp,$target,$backup)
                try { Remove-Item -LiteralPath $backup -Force } catch { Show-Warn "Backup retained: $backup" }
            } else {
                Show-Info 'Installing new executable...'
                [IO.File]::Move($temp,$target)
            }
        } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
        Show-Ok "Published: $target"
    } finally { if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force } }

    if (!$no_pause) {
        Write-Host ""
        Show-Ok ("Build completed successfully in {0:N1}s." -f $timer.Elapsed.TotalSeconds)
    }
} catch {
    $detail = "build.ps1 / ${step}: $($_.Exception.Message)"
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
