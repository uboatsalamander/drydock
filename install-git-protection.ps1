$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$root = git rev-parse --show-toplevel
if ($LASTEXITCODE -ne 0) { throw 'Initialize or clone the Git repository first.' }
if ([IO.Path]::GetFullPath($root) -ne [IO.Path]::GetFullPath($PSScriptRoot)) { throw 'Unexpected Git root.' }
$existing = git config --get core.hooksPath
if ($LASTEXITCODE -eq 0 -and $existing -ne '.githooks') { throw 'Existing hooksPath differs; review manually before replacing.' }
$hookDir = git rev-parse --git-path hooks
if ($LASTEXITCODE -ne 0) { throw 'Cannot locate existing hooks.' }
foreach ($name in @('pre-commit','pre-push')) {
    if (Test-Path -LiteralPath (Join-Path $hookDir $name)) { throw 'Existing Git hook found; review manually before switching hooksPath.' }
}
git config --local core.hooksPath .githooks
if ($LASTEXITCODE -ne 0) { throw 'Could not configure hooks.' }
Write-Host 'Publication hooks enabled for this local repository.'
