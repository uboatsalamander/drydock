param([switch]$build, [switch]$no_pause)
$ErrorActionPreference = 'Stop'
$failed = $false
try {
    & (Join-Path $PSScriptRoot 'initialize_git.ps1') -no_pause
    function Invoke-Git {
        & git.exe -C $root @args
        if ($LASTEXITCODE -ne 0) { throw "Git failed: $args" }
    }
    $root = Split-Path $PSScriptRoot -Parent
    $url = 'https://github.com/uboatsalamander/drydock.git'
    Get-Command git.exe -ErrorAction Stop | Out-Null
    $changes = @(Invoke-Git status --porcelain)
    if ($changes.Count -gt 0) { throw 'Local changes detected. Review git status before updating.' }
    Invoke-Git pull --ff-only origin main
    Write-Host "Current commit: $(Invoke-Git rev-parse HEAD)"
    if ($build) { & (Join-Path $PSScriptRoot 'build.ps1') -no_pause }

} catch {
    $failed = $true
    Write-Host $_ -ForegroundColor Red
} finally {
    if (!$no_pause -and [Environment]::UserInteractive -and !$env:CI -and !$env:GITHUB_ACTIONS -and ![Console]::IsInputRedirected) { [void](Read-Host 'Press Enter to continue') }
}
if ($failed) { throw 'DryDock operation failed.' }
