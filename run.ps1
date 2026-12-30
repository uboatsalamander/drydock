$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
# Regenerate WPF markup fields even after extracting an update with older timestamps.
$generated = Join-Path $PSScriptRoot 'src/obj'
if (Test-Path -LiteralPath $generated) {
  Remove-Item -LiteralPath $generated -Recurse -Force
}
dotnet run --project src/DryDock.csproj
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
