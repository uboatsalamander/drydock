param([switch]$no_pause)
$ErrorActionPreference = 'Stop'
$failed = $false
try {
    function Invoke-Git {
        & git.exe -C $root @args
        if ($LASTEXITCODE -ne 0) { throw "Git failed: $args" }
    }
    $root = Split-Path $PSScriptRoot -Parent
    $url = 'https://github.com/uboatsalamander/drydock.git'
    Get-Command git.exe -ErrorAction Stop | Out-Null
    if (Test-Path (Join-Path $PSScriptRoot '.git')) { throw 'Nested legacy repository detected. Use a fresh installation.' }
    if (!(Test-Path (Join-Path $root '.git'))) {
        Invoke-Git init -b main
    }
    $actual = Invoke-Git rev-parse --show-toplevel
    if ([IO.Path]::GetFullPath($actual) -ne [IO.Path]::GetFullPath($root)) { throw 'Unexpected Git root.' }
    $branch = Invoke-Git symbolic-ref --short HEAD
    if ($branch -ne 'main') { throw 'Expected main branch.' }
    $remotes = @(Invoke-Git remote)
    if ($remotes -notcontains 'origin') { Invoke-Git remote add origin $url }
    if ((Invoke-Git remote get-url origin) -ne $url) { throw 'Unexpected origin URL.' }
    $existing = & git.exe -C $root config --get core.hooksPath
    if ($LASTEXITCODE -eq 0 -and $existing -ne 'drydock/.githooks') { throw 'Existing hooksPath differs; review manually.' }
    $defaultHooks = Join-Path $root '.git/hooks'
    foreach ($name in @('pre-commit','pre-push')) {
        if (Test-Path (Join-Path $defaultHooks $name)) { throw 'Existing Git hook found; review manually.' }
        if (!(Test-Path (Join-Path $PSScriptRoot ".githooks/$name"))) { throw 'Publication hook missing.' }
    }
    Invoke-Git config --local core.hooksPath drydock/.githooks
    Invoke-Git config --local core.autocrlf false
    Invoke-Git fetch origin main
    & git.exe -C $root rev-parse --verify --quiet HEAD | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Attaching repository history...'
        # Attach history without overwriting existing ZIP files.
        Invoke-Git reset --mixed origin/main
    }
    Invoke-Git branch --set-upstream-to=origin/main main
    foreach ($dir in @('workshop','steamcmd','staging','profiles','exports','logs')) {
        New-Item -ItemType Directory -Force -Path (Join-Path $root $dir) | Out-Null
    }
    Write-Host 'Git initialized and publication protection enabled.'

} catch {
    $failed = $true
    Write-Host $_ -ForegroundColor Red
} finally {
    if (!$no_pause -and [Environment]::UserInteractive -and !$env:CI -and !$env:GITHUB_ACTIONS -and ![Console]::IsInputRedirected) { Write-Host 'Press Enter to continue ...' -NoNewline; [void][Console]::ReadLine() }
}
if ($failed) { throw 'DryDock operation failed.' }
