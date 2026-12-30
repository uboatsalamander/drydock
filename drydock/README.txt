# DryDock

DryDock is a Windows desktop tool for managing and statically analyzing UBOAT Workshop mods. Current source: v0.1 b031 (analyzer revision 5).

## Features
- Workshop discovery, batch download via SteamCMD, local inventory and immutable current/previous snapshots.
- Persistent per-mod configuration, ignore list and focused mod selection.
- Static C# / Harmony / DLL metadata / Data Sheets / asset inventory, source similarity and overlap visualization.
- SQLite analysis cache, diagnostic logs and portable application data.

Analysis is syntax-based; shared targets are not proof of incompatibility, and similarity does not establish copying. Deployment, game-symbol resolution, vanilla Data Sheets comparison and runtime integration remain planned.

## Build and run
Windows 10/11, .NET 8 SDK and NuGet access. Extract or clone the repository into a writable application root, for example `D:\DryDock`. The development scripts are in `drydock/`. Run `./run.ps1` in PowerShell, or `./build.ps1` to publish a self-contained win-x64 executable into the parent directory. Install official SteamCMD into the parent's `steamcmd/` directory to download mods.

The repository contains application source, not downloaded mods or user data. No compiled binary is bundled in a source archive. See `build.ps1` and `run.ps1` for build commands. b030 compiled on Windows; b031 validation is pending.

Run ./initialize_git.ps1 to configure Git, or ./update_from_git.ps1 to update sources. Add -build to publish after updating. Updates overwrite tracked local changes and restore missing tracked files. Untracked data is not cleaned; paths obstructing tracked files may be replaced. Scripts accept -no_pause for automation.
