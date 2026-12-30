param([switch]$no_pause)
$ErrorActionPreference = 'Stop'
$failed = $false
try {
    $root = Split-Path $PSScriptRoot -Parent
    $project = Join-Path $PSScriptRoot 'src/DryDock.csproj'
    $publish = Join-Path ([IO.Path]::GetTempPath()) ('DryDock-' + [guid]::NewGuid())
    try {
        $generated = Join-Path $PSScriptRoot 'src/obj'
        if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Recurse -Force }
        & dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o $publish
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
        $exe = Join-Path $publish 'DryDock.exe'
        if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Publish did not produce DryDock.exe.' }
        if (@(Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object FullName -ne $exe).Count -gt 0) { throw 'Unexpected loose publish files.' }
        $target = Join-Path $root 'DryDock.exe'
        $temp = Join-Path $root ('DryDock-' + [guid]::NewGuid() + '.exe')
        try {
            Copy-Item -LiteralPath $exe -Destination $temp
            if (Test-Path -LiteralPath $target) { [IO.File]::Replace($temp,$target,$null) } else { [IO.File]::Move($temp,$target) }
        } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
        Write-Host "Published: $target"
    } finally { if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force } }

} catch {
    $failed = $true
    Write-Host $_ -ForegroundColor Red
} finally {
    if (!$no_pause -and [Environment]::UserInteractive -and !$env:CI -and !$env:GITHUB_ACTIONS -and ![Console]::IsInputRedirected) { Write-Host 'Press Enter to continue ...' -NoNewline; [void][Console]::ReadLine() }
}
if ($failed) { throw 'DryDock operation failed.' }
