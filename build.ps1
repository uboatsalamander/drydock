$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$generated = Join-Path $PSScriptRoot 'src/obj'
if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Recurse -Force }
$publish = Join-Path $PSScriptRoot 'artifacts/publish'
if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
dotnet publish src/DryDock.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o $publish
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$exe = Join-Path $publish 'DryDock.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Publish did not produce DryDock.exe' }
$extra = @(Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object { $_.FullName -ne $exe })
if ($extra.Count -gt 0) { throw 'Publish contains unexpected loose files; existing executable was not replaced.' }
$target = Join-Path (Split-Path $PSScriptRoot -Parent) 'DryDock.exe'
Copy-Item -LiteralPath $exe -Destination $target -Force
Write-Host "Published: $target"
