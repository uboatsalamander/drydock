# DryDock

DryDock is a portable Windows desktop tool for managing and statically analyzing UBOAT Workshop mods. Current version: v0.1 b039 (Windows build verification pending; analyzer revision 6).

## Features

- Workshop discovery, batch downloads via SteamCMD, local inventory and current/previous snapshots.
- Per-mod configuration, ignore list and focused mod selection.
- Static C#, Harmony, DLL metadata, Data Sheets and asset analysis.
- Source similarity, overlap visualization, SQLite analysis cache and diagnostic logs.
- Optional UBOAT Vanilla baseline in Analysis, local game metadata and reconstructed C# for game modules.
- Persistent Network layout, independent All/Focused positions, zoom and pan, nearest-edge selection and same-author similarity filter.

## Installation for beginners

1. Use a Windows x64 computer (Windows 11 recommended).
2. Download and install the [Microsoft .NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0), choosing the Windows x64 **SDK**, not just the runtime. .NET 8 is out of support; migration is pending.
3. Install [Git for Windows](https://git-scm.com/download/win) using the default options. Close and reopen PowerShell after installation.
4. [Download the DryDock source ZIP](https://github.com/uboatsalamander/drydock/archive/refs/heads/main.zip). Right-click the ZIP in Explorer and choose Extract All. Move or rename the extracted repository folder to a writable location such as `C:\DryDock`. The folder should contain this README and a subfolder named `drydock`.
5. Open that subfolder in Explorer, type `powershell` in the address bar and press Enter. Check the prerequisites:

   ```powershell
   dotnet --list-sdks
   git --version
   ```

6. Download the latest source and build the application:

   ```powershell
   .\update_from_git.ps1 -build
   ```

   If PowerShell blocks script execution, review the scripts first and run the following command to allow execution for this process only:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\update_from_git.ps1 -build
   ```

7. After a successful build, open the parent folder and double-click `DryDock.exe`. No separate .NET runtime is required to run this self-contained executable.
8. To download Workshop mods, download the official Windows [SteamCMD](https://developer.valvesoftware.com/wiki/SteamCMD) ZIP and extract its contents into `C:\DryDock\steamcmd` so that `steamcmd.exe` is directly inside that folder.

The source ZIP does not contain a compiled executable, game files, downloaded mods or personal data. Visual Studio, Unity and UBOAT are not required to compile DryDock. Internet access to GitHub and NuGet is required for the initial update and build.

## Updating DryDock

Use Update → Check for updates or Update & Build in DryDock. For manual updates, close DryDock before updating. Open PowerShell in the `drydock` subfolder and run:

```powershell
.\update_from_git.ps1 -build
```

Updates restore missing tracked files and overwrite local tracked changes and local commits with the GitHub main branch. Untracked data is not cleaned, although paths obstructing tracked files may be replaced. Back up important data first. Use the script only in an end-user installation, not a development checkout with unsaved work.

For source-only updates omit `-build`. To build without updating use `.\build.ps1`. Scripts support `-no_pause` for automation.

## Getting started

Discover UBOAT Workshop mods, select the mods of interest and download them using SteamCMD. Analyze the downloaded mods and use the comparison and overlap views to investigate shared targets, similar code and data changes. Use the ignore list and focused selection to narrow the results. Configure the local game installation in Settings to include UBOAT Vanilla in Analysis. The Analysis toolbar operates on focused or all local entries.

## Repository location and load order

Choose **DryDock** or **Steam Workshop** in Repository. Configure the Steam installation path in Settings or use Auto-detect Steam. Additional Steam libraries are discovered automatically. Steam-managed files are read-only; Steam handles downloads and updates. Refresh rescans the selected location.

The Load order column in Repository and Analysis shows the configured position in UBOAT's modlist.txt, which is also used by Flotilla. Disabled means absent from a readable modlist; Unknown means the configuration is unavailable. Sort ascending to place enabled mods first. The UBOAT user data path is displayed, auto-detected or manually configured in Settings. Enable Local mods to include manifest-bearing mods from its Mods folder alongside either repository; they are read-only and use separate identities. DryDock does not modify the game's modlist, launcher configuration or Flotilla profiles. Configured order is not proof of actual runtime execution order.

Show all in Analysis toggles between all local mods and focused mods. Exclude Vanilla in the all-mods overlap map hides the vanilla node and its edges. Saved analysis reports are validated against the current files when restored; similarity comparisons are persisted per repository and validated against the complete compared corpus. Startup and repository switches reuse cached hashes when file size, last-write and creation timestamps agree, and reuse decoded reports in RAM. Refresh checks file contents again. Changes preserving all metadata may evade fast validation; use Refresh for a full check. Initial cache population may take time. Update selected and Update all use the last Workshop scan metadata; scan again before updating if needed. Earlier comparisons must be calculated once again.

## Data storage

The application root contains the executable and portable application data. Keep settings, SQLite databases, the ignore list and map_layout.json when moving an installation. The local vanilla-cache folder contains reconstructed game source for source previews and is never part of the public repository. The runtime folders are:

| Folder | Purpose |
| --- | --- |
| workshop | Downloaded mods |
| steamcmd | SteamCMD installation |
| staging | Staging files |
| profiles | Profile data |
| exports | Exported results |
| logs | Diagnostic logs |

## Troubleshooting

- If dotnet or git is not recognized, install the required SDK or Git and reopen PowerShell.
- If scripts are blocked, use the process-only command above after reviewing the scripts.
- If executable replacement fails, close DryDock and retry. Check the colored error output for the failing step.
- If a legacy hooks path is detected, the initializer updates the known old path automatically. Unknown custom hook paths require manual review.
- If Workshop downloads fail, check SteamCMD installation and network access.
- A dotnet workload update notice is not itself a build failure.

## Limitations and roadmap

Analysis is static and syntax-based. Shared targets do not prove incompatibility, and similarity does not establish copying. Vanilla metadata covers the managed DLLs; reconstructed C# comparison is limited to com.uboat.* and Assembly-CSharp* assemblies. Harmony target matching is a candidate name match, not overload resolution. Semantic vanilla Data Sheets diffs, deployment and runtime integration are planned. Initial vanilla analysis and broad comparisons may be resource intensive.

See [build instructions](drydock/BUILD.txt) and [changelog](drydock/CHANGELOG.txt) for more details.

## License

Original DryDock project files are copyright (c) 2026 uboatsalamander and licensed under [CC BY-NC-SA 4.0 International](https://creativecommons.org/licenses/by-nc-sa/4.0/). See LICENSE. Third-party dependencies and game content retain their respective licenses.

## b037 Unity bundle inspection

UnityFS bundles are detected by the first 64 bytes, regardless of extension. Analysis inventories serialized objects, local container paths and external references, and hashes bundle and serialized object bytes. Assets overlaps include bundle names, internal paths and matching object hashes; these are candidates, not confirmed conflicts. External streamed payloads are not included in object hashes. Legacy bundle formats are identified only. Inspection limits: 256 MiB input, 512 MiB declared unpacked data, 10,000 entries and 100,000 objects per bundle. Missing type trees limit names and paths. Analyzer revision 6 requires reanalysis. AssetsTools.NET 3.0.6 is a third-party MIT dependency. Windows compilation and runtime validation are pending.

## b038 AI Post-analysis
Export static evidence and source snippets, submit to an external AI, then import its validated report with the original export. AI results are stored separately and shown in Analysis and the network map. Includes Overview redesign, compact settings and UI fixes. Windows build and end-to-end verification pending.

## b039 AI Post-analysis improvements
Sparse coverage, scoped exports, statistics, automatic original export lookup and improved map controls. Schema 2 requires a new export and report; schema 1 reports are not supported. Windows verification pending.
