param([switch]$no_pause)
$ErrorActionPreference = 'Stop'
$failed = $false
try {
    $generated = Join-Path $PSScriptRoot 'src/obj'
    if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Recurse -Force }
    & dotnet run --project (Join-Path $PSScriptRoot 'src/DryDock.csproj')
    if ($LASTEXITCODE -ne 0) { throw 'Run failed.' }

} catch {
    $failed = $true
    Write-Host $_ -ForegroundColor Red
} finally {
    if (!$no_pause -and [Environment]::UserInteractive -and !$env:CI -and !$env:GITHUB_ACTIONS -and ![Console]::IsInputRedirected) { Write-Host 'Press Enter to continue ...' -NoNewline; [void][Console]::ReadLine() }
}
if ($failed) { throw 'DryDock operation failed.' }
